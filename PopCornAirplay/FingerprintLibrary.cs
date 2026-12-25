using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PopCornAirplay;

public record FingerprintEntry(TrackInfo Track, double Duration, double Step, byte[] Fingerprint, string Path, long Size, long Modified,
    double Start = 0, bool Excerpt = false);
public record FingerprintMatch(FingerprintEntry Entry, double Position, double Score);

// A private, local reference library. No audio or fingerprints are sent to a server.
public sealed class FingerprintLibrary
{
    public static FingerprintLibrary Shared { get; } = new();
    public static FingerprintLibrary Recognized { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopCornAirplay", "recognized-fingerprints.json"));
    private readonly string file;
    private readonly object gate = new();
    private Task<List<FingerprintEntry>>? loaded;
    private readonly SemaphoreSlim rememberGate = new(1, 1);
    public FingerprintLibrary(string? file = null) => this.file = file ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopCornAirplay", "fingerprints.json");
    public bool Exists { get { try { return File.Exists(file) && new FileInfo(file).Length > 2; } catch (IOException) { return false; } } }
    private Task<List<FingerprintEntry>> EntriesAsync()
    {
        lock (gate) return loaded ??= Task.Run(() => {
            try {
                if (!File.Exists(file) || new FileInfo(file).Length > 128 * 1024 * 1024) return new List<FingerprintEntry>();
                return JsonSerializer.Deserialize<List<FingerprintEntry>>(File.ReadAllText(file)) ?? new();
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
        });
    }
    private async Task SaveAsync(List<FingerprintEntry> entries, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entries), ct);
            File.Move(temp, file, true);
            lock (gate) loaded = Task.FromResult(entries);
        } finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    public async Task ClearAsync() => await SaveAsync(new(), CancellationToken.None);

    public async Task RememberAsync(TrackInfo track, double start, double step, byte[] fingerprint) {
        if (fingerprint.Length < 128 || fingerprint.Length % 4 != 0 || step <= 0 || step > 1 || start < 0) return;
        await rememberGate.WaitAsync();
        try {
            var entries = new List<FingerprintEntry>(await EntriesAsync());
            if (entries.Any(e => e.Track == track && Math.Abs(e.Start - start) < 3)) return;
            entries.Add(new(track, 0, step, fingerprint, "", 0, 0, start, true));
            if (entries.Count > 500) entries.RemoveRange(0, entries.Count - 500);
            await SaveAsync(entries, CancellationToken.None);
        } finally { rememberGate.Release(); }
    }

    public async Task<int> IndexFolderAsync(string folder, string helper, Action<ProcessStartInfo> configure,
        IProgress<string> progress, CancellationToken ct)
    {
        var entries = new List<FingerprintEntry>(await EntriesAsync());
        var paths = await Task.Run(() => Directory.EnumerateFiles(folder, "*", new EnumerationOptions {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
        }).Where(p => new[] { ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus", ".wma", ".aiff" }
            .Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Take(2001).ToList(), ct);
        if (paths.Count > 2000) throw new IOException("Choose a folder with at most 2,000 audio files.");
        int count = 0, processed = 0;
        try {
            foreach (string path in paths) {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                long modified = info.LastWriteTimeUtc.Ticks;
                progress.Report($"Indexing {++processed}/{paths.Count} · {info.Name}");
                if (entries.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase) && e.Size == info.Length && e.Modified == modified)) continue;
                var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add(path); configure(start);
                using var process = Process.Start(start);
                if (process == null) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                try {
                    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                    await process.WaitForExitAsync(timeout.Token);
                    string text = await output; _ = await errors;
                    var entry = ParseIndex(text, path, info.Length, modified);
                    if (process.ExitCode == 0 && entry != null) {
                        entries.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
                        entries.Add(entry); count++;
                    }
                } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
                    if (!process.HasExited) process.Kill(true);
                } finally { if (!process.HasExited) process.Kill(true); }
            }
        } finally { if (count > 0) await SaveAsync(entries, CancellationToken.None); }
        return count;
    }
    public static FingerprintEntry? ParseIndex(string output, string path, long size, long modified)
    {
        byte[]? fp = null; string[] tags = Array.Empty<string>(); double duration = 0, step = 0;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            try {
                if (parts.Length == 2 && parts[0] == "POPCORNAIRPLAY_INDEX") fp = Convert.FromBase64String(parts[1]);
                else if (parts.Length == 5 && parts[0] == "POPCORNAIRPLAY_INDEX_TAGS") tags = parts.Skip(1).Select(Decode).ToArray();
                else if (parts.Length == 2 && long.TryParse(parts[1], out long n)) {
                    if (parts[0] == "POPCORNAIRPLAY_INDEX_DURATION") duration = n / 1000.0;
                    if (parts[0] == "POPCORNAIRPLAY_INDEX_STEP") step = n / 1000000.0;
                }
            } catch (FormatException) { return null; }
        }
        if (fp == null || fp.Length < 128 || fp.Length % 4 != 0 || step <= 0 || step > 1 || duration <= 0) return null;
        string name = System.IO.Path.GetFileNameWithoutExtension(path), artist = "", title = name;
        int separator = name.IndexOf(" - ", StringComparison.Ordinal);
        if (separator > 0) { artist = name[..separator]; title = name[(separator + 3)..]; }
        if (tags.Length == 4) { if (tags[0].Length > 0) title = tags[0]; if (tags[1].Length > 0) artist = tags[1]; }
        return new(new TrackInfo(title, artist, tags.Length == 4 ? tags[2] : "", tags.Length == 4 ? tags[3] : ""),
            duration, step, fp, path, size, modified);
    }
    private static string Decode(string value) => value == "-" ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(value));
    public async Task<FingerprintMatch?> MatchAsync(byte[] query, CancellationToken ct)
    {
        var entries = await EntriesAsync();
        return await Task.Run(() => Match(entries, query, ct), ct);
    }
    public static FingerprintMatch? Match(IReadOnlyList<FingerprintEntry> entries, byte[] query, CancellationToken ct = default)
    {
        if (query.Length < 128 || query.Length % 4 != 0) return null;
        var q = MemoryMarshal.Cast<byte, uint>(query.AsSpan());
        var unique = new HashSet<uint>(); foreach (uint x in q) unique.Add(x);
        if (unique.Count < 12) return null;
        FingerprintMatch? best = null; double second = 0;
        foreach (var entry in entries) {
            ct.ThrowIfCancellationRequested();
            if (entry.Fingerprint.Length % 4 != 0 || entry.Step <= 0) continue;
            var f = MemoryMarshal.Cast<byte, uint>(entry.Fingerprint.AsSpan());
            if (!entry.Excerpt && f.Length < q.Length) continue;
            double local = 0; int at = 0;
            if (entry.Excerpt) {
                const int minimum = 32;
                for (int shift = -q.Length + minimum; shift <= f.Length - minimum; shift++) {
                    int begin = Math.Max(0, -shift), end = Math.Min(q.Length, f.Length - shift);
                    int diff = 0;
                    for (int i = begin; i < end; i++) diff += BitOperations.PopCount(f[shift + i] ^ q[i]);
                    double score = 1.0 - diff / (32.0 * (end - begin));
                    // Prefer longer overlaps when scores are otherwise similar.
                    score -= .025 * (1.0 - (end - begin) / (double)Math.Max(q.Length, f.Length));
                    if (score > local) { local = score; at = shift; }
                }
            } else {
            for (int start = 0; start <= f.Length - q.Length; start++) {
                int coarse = 0, samples = 0;
                for (int i = 0; i < q.Length; i += 6) { coarse += BitOperations.PopCount(f[start + i] ^ q[i]); samples++; }
                if (coarse > samples * 9) continue;
                int diff = 0;
                for (int i = 0; i < q.Length; i++) diff += BitOperations.PopCount(f[start + i] ^ q[i]);
                double score = 1.0 - diff / (32.0 * q.Length);
                if (score > local) { local = score; at = start; }
            }
            }
            if (best == null || local > best.Score) {
                if (best != null && best.Entry.Track != entry.Track) second = Math.Max(second, best.Score);
                double position = Math.Max(0, entry.Start + at * entry.Step + 12);
                best = new(entry, entry.Duration > 0 ? Math.Min(entry.Duration, position) : position, local);
            } else if (best.Entry.Track != entry.Track) second = Math.Max(second, local);
        }
        return best != null && best.Score >= 0.83 && best.Score - second >= 0.04 ? best : null;
    }
}
