using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PopCornAirplay;

public record TrackInfo(string Title, string Artist, string Album = "", string Genre = "");
public record LyricWord(double Seconds, string Text);
public record LyricLine(double Seconds, string Text, IReadOnlyList<LyricWord>? Words = null);

public static class LrcParser
{
    private static readonly Regex Stamp = new(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex Offset = new(@"\[offset\s*:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WordStamp = new(@"<(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?>", RegexOptions.Compiled);

    public static List<LyricLine> Parse(string? lrc)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(lrc)) return lines;
        var offsetMatch = Offset.Match(lrc);
        double offset = offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out var ms) ? Math.Clamp(ms, -600000, 600000) / 1000.0 : 0;
        foreach (var raw in lrc.Replace("\r", "").Split('\n'))
        {
            var stamps = Stamp.Matches(raw);
            if (stamps.Count == 0) continue;
            string text = WordStamp.Replace(Stamp.Replace(raw, ""), "").Trim();
            foreach (Match stamp in stamps)
            {
                int minutes = int.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture);
                int seconds = int.Parse(stamp.Groups[2].Value, CultureInfo.InvariantCulture);
                if (seconds >= 60) continue;
                string fraction = stamp.Groups[3].Value;
                double part = fraction.Length == 0 ? 0 : int.Parse(fraction, CultureInfo.InvariantCulture) / Math.Pow(10, fraction.Length);
                var words = new List<LyricWord>();
                var wordStamps = WordStamp.Matches(raw);
                if (wordStamps.Count > 0) {
                    string prefix = Stamp.Replace(raw[..wordStamps[0].Index], "");
                    if (!string.IsNullOrWhiteSpace(prefix)) words.Add(new(Math.Max(0, minutes * 60 + seconds + part - offset), prefix));
                }
                for (int i = 0; i < wordStamps.Count; i++) {
                    var w = wordStamps[i];
                    int wm = int.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture);
                    int ws = int.Parse(w.Groups[2].Value, CultureInfo.InvariantCulture);
                    if (ws >= 60) continue;
                    string wf = w.Groups[3].Value;
                    double wp = wf.Length == 0 ? 0 : int.Parse(wf, CultureInfo.InvariantCulture) / Math.Pow(10, wf.Length);
                    int start = w.Index + w.Length, end = i + 1 < wordStamps.Count ? wordStamps[i+1].Index : raw.Length;
                    string value = raw[start..end];
                    if (!string.IsNullOrWhiteSpace(value)) words.Add(new(Math.Max(0, wm * 60 + ws + wp - offset), value));
                }
                lines.Add(new LyricLine(Math.Max(0, minutes * 60 + seconds + part - offset), text, words.Count > 0 ? words : null));
            }
        }
        return lines.OrderBy(l => l.Seconds).ToList();
    }

    // Instrumental cues are lyric content. Keep them intact and let the view use
    // a font that contains music notation glyphs instead of the Persian text face.
    public static bool IsMusicOnlyMarker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        bool hasMusicSymbol = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) continue;
            int value = rune.Value;
            if (!((value >= 0x2669 && value <= 0x266F) || (value >= 0x1D100 && value <= 0x1D1FF))) return false;
            hasMusicSymbol = true;
        }
        return hasMusicSymbol;
    }

    public static IReadOnlyList<LyricWord> WordTiming(LyricLine line, double end)
    {
        if (line.Words is { Count: > 0 }) return line.Words;
        var parts = Regex.Matches(line.Text, @"\S+\s*").Select(m => m.Value).ToArray();
        double length = Math.Clamp(end - line.Seconds, .2, 12);
        return parts.Select((text, i) => new LyricWord(line.Seconds + length * i / parts.Length, text)).ToArray();
    }

    // Untimed text cannot be precisely synchronized. These positions are estimates
    // for display only and are never written back as source LRC timestamps.
    public static List<LyricLine> Estimate(string plain, double duration)
    {
        var text = plain.Replace("\r", "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !Regex.IsMatch(s, @"^\[(?:verse|chorus|bridge|intro|outro|refrain|hook)(?:\s+\d+)?\]$", RegexOptions.IgnoreCase))
            .ToArray();
        if (text.Length < 2) return new();
        if (!double.IsFinite(duration) || duration <= 0) duration = 8 + text.Length * 3.5;
        double intro = Math.Min(10, duration * .06), outro = Math.Min(10, duration * .04);
        double available = Math.Max(0, duration - intro - outro);
        var weights = text.Select(s => Math.Max(4, s.Count(char.IsLetterOrDigit))).ToArray();
        double total = weights.Sum(), elapsed = intro;
        var lines = new List<LyricLine>(text.Length);
        for (int i = 0; i < text.Length; i++) {
            lines.Add(new(elapsed, text[i]));
            elapsed += available * weights[i] / total;
        }
        return lines;
    }

    public static int CurrentIndex(IReadOnlyList<LyricLine> lines, double seconds)
    {
        int lo = 0, hi = lines.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (lines[mid].Seconds <= seconds) lo = mid + 1; else hi = mid; }
        return lo - 1;
    }
}

// All calls are made on the UI thread. Audio packets refresh the clock while playing.
public sealed class PlaybackClock
{
    private double position, duration;
    private double playbackRate = 1, lastReportedPosition;
    private long positionStamp, audioStamp, lastReportedStamp;
    private bool hasPosition, hasAudio, stopped, estimated, reference, remote, remotePaused, signalKnown, signalActive;
    private bool hasReportedPosition, reportedRemote;
    private readonly Func<long> timestamp;
    private readonly long frequency;
    public PlaybackClock() : this(Stopwatch.GetTimestamp, Stopwatch.Frequency) { }
    public PlaybackClock(Func<long> timestamp, long frequency) {
        this.timestamp = timestamp; this.frequency = frequency > 0 ? frequency : throw new ArgumentOutOfRangeException(nameof(frequency));
    }
    public bool HasPosition => hasPosition;
    public bool IsEstimated => hasPosition && estimated;
    public bool IsReference => hasPosition && reference;
    public bool IsRemote => hasPosition && remote;
    public bool IsRemotePaused => IsRemote && remotePaused;
    public bool IsSignalPaused => estimated && signalKnown && !signalActive;
    public bool IsStopped => stopped;
    public double PlaybackRate => playbackRate;
    public bool HasAudio => hasAudio && !stopped && (timestamp() - audioStamp) / (double)frequency < 1.5;
    public void SetPosition(double seconds, double length)
    {
        if (!double.IsFinite(seconds) || !double.IsFinite(length) || seconds < 0 || length <= 0 || seconds > length) return;
        position = seconds; duration = length; positionStamp = timestamp(); hasPosition = true;
        estimated = stopped = reference = remote = remotePaused = false; playbackRate = 1; hasReportedPosition = false;
    }
    public void SetReportedPosition(double seconds, double length) {
        SetTrackedPosition(seconds, length, false, true);
    }
    public void SetRemotePosition(double seconds, double length, bool playing) {
        SetTrackedPosition(seconds, length, true, playing);
    }
    private void SetTrackedPosition(double seconds, double length, bool isRemote, bool playing) {
        if (!double.IsFinite(seconds) || !double.IsFinite(length) || seconds < 0 || length <= 0 || seconds > length) return;
        long now = timestamp();
        if (playing && hasReportedPosition && hasPosition && !stopped && reportedRemote == isRemote) {
            double elapsed = (now - lastReportedStamp) / (double)frequency;
            double delta = seconds - lastReportedPosition;
            if (elapsed is >= .2 and <= 8 && delta >= 0) {
                double observedRate = delta / elapsed;
                if (double.IsFinite(observedRate) && observedRate is >= .5 and <= 2.0)
                    playbackRate = playbackRate * .5 + observedRate * .5;
                else playbackRate = 1;
            } else playbackRate = 1;
        } else playbackRate = 1;
        position = seconds; duration = length; positionStamp = now; hasPosition = true;
        estimated = reference = stopped = false; remote = isRemote; remotePaused = isRemote && !playing;
        hasReportedPosition = playing; reportedRemote = isRemote;
        lastReportedPosition = seconds; lastReportedStamp = now;
    }
    public void InvalidateRemotePosition() {
        if (!remote) return;
        position = duration = 0; hasPosition = remote = remotePaused = estimated = reference = hasReportedPosition = false;
        playbackRate = 1;
    }
    public void SetReferencePosition(double seconds) {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > 86400) return;
        position = seconds; duration = 0; positionStamp = timestamp(); hasPosition = reference = true;
        estimated = stopped = remote = remotePaused = false; playbackRate = 1; hasReportedPosition = false;
    }
    public void SetEstimatedPosition(double seconds) {
        if (!double.IsFinite(seconds) || seconds < 0) return;
        position = seconds; positionStamp = timestamp(); hasPosition = estimated = true;
        stopped = reference = remote = remotePaused = false; duration = 0; playbackRate = 1; hasReportedPosition = false;
    }
    public void SetSignal(bool active) {
        if (signalKnown && signalActive == active) return;
        long now = timestamp();
        if (estimated && hasPosition) { position = PositionAt(now); positionStamp = now; }
        signalKnown = true; signalActive = active;
    }
    public void AudioActive() {
        long now = timestamp();
        if (stopped) {
            position = duration = 0; hasPosition = hasAudio = stopped = reference = remote = remotePaused = hasReportedPosition = false;
            playbackRate = 1;
        }
        // Packet arrival can include silence, notifications or a song already in progress.
        // Wait for a real position or an explicit user alignment before advancing lyrics.
        else if (hasAudio && (now - audioStamp) / (double)frequency > .75) {
            position = PositionAt(now); positionStamp = now;
        }
        audioStamp = now; hasAudio = true;
    }
    public double Duration => duration;
    private double PositionAt(long now) {
        if (!hasPosition) return 0;
        if (stopped || remotePaused || (estimated && signalKnown && !signalActive)) return position;
        long until = remote ? now : !hasAudio ? positionStamp : Math.Min(now, audioStamp + (long)(frequency * .75));
        double value = position + Math.Max(0, (until - positionStamp) / (double)frequency) * playbackRate;
        return duration > 0 ? Math.Min(duration, value) : value;
    }
    public double Position => PositionAt(timestamp());
    public void Stop() {
        long now = timestamp(); position = PositionAt(now); positionStamp = now;
        hasAudio = false; stopped = hasPosition; hasReportedPosition = false; playbackRate = 1;
    }
    public void Reset() {
        position = duration = lastReportedPosition = 0; positionStamp = audioStamp = lastReportedStamp = 0;
        playbackRate = 1; hasPosition = hasAudio = stopped = estimated = reference = remote = remotePaused = signalKnown = signalActive = hasReportedPosition = false;
    }
}
