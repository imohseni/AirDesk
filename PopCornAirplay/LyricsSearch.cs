using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace PopCornAirplay;

public sealed partial class LyricsService
{
    public bool LastSearchUnavailable { get; private set; }
    public async Task SaveResolvedAsync(TrackInfo input, LyricsResult result, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(result.Synced) && string.IsNullOrWhiteSpace(result.Plain)) return;
        await SaveCacheAsync(result.Track, result, ct);
        string canonical = CachePath(result.Track);
        if (File.Exists(canonical)) {
            try { File.Delete(Path.ChangeExtension(canonical, ".alias")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (CachePath(input) != canonical) await SaveAliasAsync(CachePath(input), canonical, ct, true);
        var inputWithoutAlbum = input with { Album = "" };
        if (CachePath(inputWithoutAlbum) != canonical && CachePath(inputWithoutAlbum) != CachePath(input))
            await SaveAliasAsync(CachePath(inputWithoutAlbum), canonical, ct, false);
        var withoutAlbum = result.Track with { Album = "" };
        if (CachePath(withoutAlbum) != CachePath(input) && CachePath(withoutAlbum) != canonical)
            await SaveAliasAsync(CachePath(withoutAlbum), canonical, ct, false);
    }

    private async Task SaveAliasAsync(string key, string canonical, CancellationToken ct, bool overwrite)
    {
        string alias = Path.ChangeExtension(key, ".alias"), temp = alias + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Directory.CreateDirectory(cacheDir);
            if (!overwrite && (File.Exists(key) || File.Exists(alias))) return;
            await File.WriteAllTextAsync(temp, Path.GetFileNameWithoutExtension(canonical), ct);
            File.Move(temp, alias, overwrite);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public Task<List<LyricsCandidate>> LocalCandidatesAsync(TrackInfo track, double duration, CancellationToken ct) => Task.Run(() =>
    {
        var candidates = new List<LyricsCandidate>();
        try {
            if (!Directory.Exists(cacheDir)) return candidates;
            foreach (string path in Directory.EnumerateFiles(cacheDir, "*.json").Take(5000)) {
                ct.ThrowIfCancellationRequested();
                try {
                    if (new FileInfo(path).Length > 8 * 1024 * 1024) continue;
                    var data = JsonSerializer.Deserialize<LyricsResult>(File.ReadAllText(path));
                    if (data == null || (data.Synced.Length == 0 && data.Plain.Length == 0)) continue;
                    double candidateDuration = data.Duration;
                    double score = LyricsMatching.Score(track, data.Track, duration, candidateDuration);
                    if (score >= 0.46 && !candidates.Any(c => c.Result.Track == data.Track))
                        candidates.Add(new(data, candidateDuration, score, LyricsMatching.Exact(track, data.Track), true));
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return candidates.OrderByDescending(c => c.Score).Take(8).ToList();
    }, ct);

    public async Task<List<LyricsCandidate>> SearchAsync(TrackInfo track, double duration, CancellationToken ct)
    {
        LastSearchUnavailable = false;
        var rows = new List<LyricsCandidate>();
        string title = Uri.EscapeDataString(track.Title), artist = Uri.EscapeDataString(track.Artist);
        var queries = new List<string>();
        string simple = LyricsMatching.SearchTitle(track);
        if (simple.Length > 0 && simple != track.Title && track.Artist.Length > 0)
            queries.Add("track_name=" + Uri.EscapeDataString(simple) + "&artist_name=" + artist);
        var parts = System.Text.RegularExpressions.Regex.Split(LyricsMatching.Clean(track.Title), @"\s+[-–—|]\s+");
        if (parts.Length == 2 && parts.All(p => p.Length > 0)) {
            queries.Add("track_name=" + Uri.EscapeDataString(parts[1]) + "&artist_name=" + Uri.EscapeDataString(parts[0]));
            queries.Add("track_name=" + Uri.EscapeDataString(parts[0]) + "&artist_name=" + Uri.EscapeDataString(parts[1]));
        }
        if (track.Artist.Length > 0) queries.Add($"track_name={title}&artist_name={artist}");
        queries.AddRange(LyricsMatching.SearchTerms(track).Where(s => s.Length > 0).Distinct().Take(4)
            .Select(s => "q=" + Uri.EscapeDataString(s)));
        if (simple.Length > 0) queries.Add("q=" + Uri.EscapeDataString(simple));
        int successes = 0, failures = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        foreach (string query in queries.Distinct().Take(7)) {
            try {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                request.CancelAfter(TimeSpan.FromSeconds(7));
                using var json = JsonDocument.Parse(await Http.GetByteArrayAsync("https://lrclib.net/api/search?" + query, request.Token));
                if (json.RootElement.ValueKind != JsonValueKind.Array) continue;
                successes++; failures = 0;
                foreach (var item in json.RootElement.EnumerateArray()) {
                    string synced = Str(item, "syncedLyrics"), plain = Str(item, "plainLyrics");
                    if (synced.Length == 0 && plain.Length == 0) continue;
                    var canonical = new TrackInfo(Str(item, "trackName"), Str(item, "artistName"), Str(item, "albumName"));
                    if (canonical.Title.Length == 0 || canonical.Artist.Length == 0) continue;
                    double length = Num(item, "duration") ?? 0;
                    double score = LyricsMatching.Score(track, canonical, duration, length);
                    if (score < 0.46) continue;
                    if (rows.Any(r => r.Result.Track == canonical && r.Duration == length && r.Result.Synced == synced && r.Result.Plain == plain)) continue;
                    rows.Add(new(new LyricsResult(canonical, synced, plain, Duration: length), length, score, LyricsMatching.Exact(track, canonical)));
                }
                if (rows.Any(r => r.Exact) || LyricsService.BestAvailableMatch(rows, duration) is { Score: >= .82 } ||
                    (rows.Any(r => r.Score >= .85 &&
                    LyricsMatching.Clean(r.Result.Track.Title) == r.Result.Track.Title &&
                    LyricsMatching.SearchTitle(r.Result.Track) == r.Result.Track.Title) && successes >= 1)) break;
            } catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) {
                failures++;
            }
            ct.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) break;
            if (failures >= 2) break;
        }
        LastSearchUnavailable = successes == 0 && failures > 0;
        return rows.OrderByDescending(r => r.Score)
            .ThenBy(r => duration > 0 && r.Duration > 0 ? Math.Abs(r.Duration - duration) : double.MaxValue)
            .ThenByDescending(r => r.Result.Synced.Length > 0)
            .GroupBy(r => (LyricsMatching.Fold(r.Result.Track.Title), LyricsMatching.Fold(r.Result.Track.Artist),
                LyricsMatching.Fold(r.Result.Plain.Length > 0 ? r.Result.Plain :
                    string.Join(" ", LrcParser.Parse(r.Result.Synced).Select(l => l.Text)))))
            .Select(g => g.First()).Take(12).ToList();
    }

    public static LyricsCandidate? AutomaticMatch(IReadOnlyList<LyricsCandidate> rows, double duration)
    {
        var exact = rows.Where(r => r.Exact && (duration <= 0 || r.Duration <= 0 || Math.Abs(duration - r.Duration) <= 5)).ToList();
        if (exact.Count == 0) return null;
        // Timestamps often differ across releases even when the words are identical.
        // Compare the words before treating these as separate editions.
        string Words(LyricsCandidate row) => LyricsMatching.Fold(row.Result.Plain.Length > 0
            ? row.Result.Plain : string.Join(" ", LrcParser.Parse(row.Result.Synced).Select(l => l.Text)));
        if (exact.Select(Words).Distinct().Count() > 1) return null;
        return exact.OrderByDescending(r => r.Score)
            .ThenBy(r => duration > 0 && r.Duration > 0 ? Math.Abs(r.Duration - duration) : double.MaxValue)
            .ThenByDescending(r => r.Result.Synced.Length > 0).First();
    }

    // Search already removes unrelated titles. The UI should show the strongest remaining
    // result immediately; users can open Matches to replace it with another edition.
    public static LyricsCandidate? BestAvailableMatch(IReadOnlyList<LyricsCandidate> rows, double duration)
    {
        var exact = AutomaticMatch(rows, duration);
        if (exact != null) return exact;
        return rows.Where(r => !string.IsNullOrWhiteSpace(r.Result.Synced) || !string.IsNullOrWhiteSpace(r.Result.Plain))
            .OrderByDescending(r => r.Score)
            .ThenBy(r => duration > 0 && r.Duration > 0 ? Math.Abs(duration - r.Duration) : double.MaxValue)
            .ThenByDescending(r => r.Local)
            .ThenByDescending(r => r.Result.Synced.Length > 0)
            .FirstOrDefault();
    }
}
