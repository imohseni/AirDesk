using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PopCornAirplay;

public record LyricsResult(TrackInfo Track, string Synced = "", string Plain = "", string ReleaseDate = "",
    string Country = "", int? TrackCount = null, byte[]? Cover = null, string CoverSource = "", string AlbumUrl = "",
    double Duration = 0);

public sealed partial class LyricsService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim BrainzGate = new(1, 1);
    private static DateTimeOffset lastBrainzRequest = DateTimeOffset.MinValue;
    private readonly string cacheDir;
    public LyricsService(string? cacheDirectory = null) => cacheDir = cacheDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopCornAirplay", "lyrics-cache");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 5 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PopCornAirplay/13.0 (personal Windows AirPlay receiver)");
        return client;
    }
    public static string Normalize(string? value) => new string((value ?? "").Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private string CachePath(TrackInfo track)
    {
        string key = string.Join("\n", Normalize(track.Title), Normalize(track.Artist), Normalize(track.Album));
        return Path.Combine(cacheDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }
    public async Task<LyricsResult?> ReadCacheAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            async Task<string> ResolvePath(TrackInfo key) {
                string path = CachePath(key);
                string alias = Path.ChangeExtension(path, ".alias");
                if (File.Exists(alias) && new FileInfo(alias).Length <= 64) {
                    string target = (await File.ReadAllTextAsync(alias, ct)).Trim();
                    if (target.Length == 64 && target.All(Uri.IsHexDigit))
                        path = Path.Combine(cacheDir, target + ".json");
                }
                return path;
            }
            var path = await ResolvePath(track);
            if (!File.Exists(path) && !string.IsNullOrWhiteSpace(track.Album))
                path = await ResolvePath(track with { Album = "" });
            if (!File.Exists(path) || new FileInfo(path).Length > 8 * 1024 * 1024) return null;
            return JsonSerializer.Deserialize<LyricsResult>(await File.ReadAllTextAsync(path, ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public async Task SaveCacheAsync(TrackInfo key, LyricsResult result, CancellationToken ct)
    {
        string? temp = null;
        try
        {
            Directory.CreateDirectory(cacheDir);
            string path = CachePath(key); temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            // Apple promotional artwork is displayed with its store link and is not retained on disk.
            var saved = result.CoverSource == "Apple" ? result with { Cover = null } : result;
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(saved), ct);
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { if (temp != null) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    public async Task<LyricsResult> LookupAsync(TrackInfo track, double duration, CancellationToken ct)
    {
        var rows = await SearchAsync(track, duration, ct);
        var match = AutomaticMatch(rows, duration);
        if (match == null) return new LyricsResult(track);
        var data = match.Result;
        if (!string.IsNullOrWhiteSpace(track.Album))
            data = data with { Track = data.Track with { Album = track.Album, Genre = track.Genre } };
        return await CompleteAsync(data, ct);
    }
    public async Task<LyricsResult> CompleteAsync(LyricsResult result, CancellationToken ct)
    {
        var track = result.Track;
        string albumName = result.Track.Album;
        if (string.IsNullOrWhiteSpace(albumName) || string.IsNullOrWhiteSpace(track.Artist)) return result;
        try
        {
            string query = "release:\"" + EscapeLucene(albumName) + "\" AND artist:\"" + EscapeLucene(track.Artist) + "\"";
            string url = "https://musicbrainz.org/ws/2/release/?fmt=json&limit=8&query=" + Uri.EscapeDataString(query);
            byte[] data = await BrainzGetAsync(url, ct);
            using var json = JsonDocument.Parse(data);
            if (json.RootElement.TryGetProperty("releases", out var releases) && releases.ValueKind == JsonValueKind.Array)
            {
                var release = releases.EnumerateArray().FirstOrDefault(x => Normalize(Str(x, "title")) == Normalize(albumName) &&
                    Normalize(Credit(x)) == Normalize(track.Artist));
                if (release.ValueKind == JsonValueKind.Object && Guid.TryParse(Str(release, "id"), out var id))
                {
                    int? count = null;
                    if (int.TryParse(Str(release, "track-count"), out int n)) count = n;
                    result = result with { ReleaseDate = Str(release, "date"), Country = Str(release, "country"), TrackCount = count,
                        AlbumUrl = $"https://musicbrainz.org/release/{id}" };
                    try
                    {
                        byte[] art;
                        try { art = await Http.GetByteArrayAsync($"https://coverartarchive.org/release/{id}/front-1200", ct); }
                        catch (HttpRequestException) { art = await Http.GetByteArrayAsync($"https://coverartarchive.org/release/{id}/front-500", ct); }
                        if (IsImage(art)) result = result with { Cover = art, CoverSource = "Cover Art Archive" };
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { }
        ct.ThrowIfCancellationRequested();
        if (result.Cover == null) result = await AppleAlbumAsync(result, ct);
        return result;
    }
    private static async Task<LyricsResult> AppleAlbumAsync(LyricsResult result, CancellationToken ct)
    {
        // Search results include the album's store link. Display it with the artwork.
        try {
            string term = Uri.EscapeDataString(result.Track.Artist + " " + result.Track.Album);
            using var json = JsonDocument.Parse(await Http.GetByteArrayAsync(
                "https://itunes.apple.com/search?entity=album&limit=10&term=" + term, ct));
            if (!json.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array) return result;
            var album = rows.EnumerateArray().FirstOrDefault(x => Normalize(Str(x, "collectionName")) == Normalize(result.Track.Album)
                && Normalize(Str(x, "artistName")) == Normalize(result.Track.Artist));
            if (album.ValueKind != JsonValueKind.Object) return result;
            string link = Str(album, "collectionViewUrl"), image = Str(album, "artworkUrl100");
            if (!Uri.TryCreate(link, UriKind.Absolute, out var store) || store.Scheme != "https" ||
                !(store.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase) || store.Host.Equals("itunes.apple.com", StringComparison.OrdinalIgnoreCase))) return result;
            if (!Uri.TryCreate(image, UriKind.Absolute, out var artUri) || artUri.Scheme != "https" ||
                !artUri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)) return result;
            byte[] art = await Http.GetByteArrayAsync(artUri, ct);
            if (!IsImage(art)) return result;
            int? count = int.TryParse(Str(album, "trackCount"), out int n) ? n : result.TrackCount;
            string date = Str(album, "releaseDate");
            if (DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var release))
                date = release.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return result with { Cover = art, CoverSource = "Apple", AlbumUrl = link,
                ReleaseDate = string.IsNullOrEmpty(result.ReleaseDate) ? date : result.ReleaseDate, TrackCount = count };
        } catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return result; }
    }
    private static async Task<byte[]> BrainzGetAsync(string url, CancellationToken ct)
    {
        await BrainzGate.WaitAsync(ct);
        try
        {
            var delay = lastBrainzRequest.AddMilliseconds(1100) - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            lastBrainzRequest = DateTimeOffset.UtcNow;
            return await Http.GetByteArrayAsync(url, ct);
        }
        finally { BrainzGate.Release(); }
    }
    private static string EscapeLucene(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string Str(JsonElement x, string name) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v)
        ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.ToString() : "" : "";
    private static double? Num(JsonElement x, string name) {
        if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return n;
        return null;
    }
    private static string Credit(JsonElement x) => x.TryGetProperty("artist-credit", out var c) && c.ValueKind == JsonValueKind.Array
        ? string.Concat(c.EnumerateArray().Select(a => Str(a, "name") + Str(a, "joinphrase"))) : "";
    public static bool IsImage(byte[] bytes) => bytes.Length > 8 && bytes.Length <= 5 * 1024 * 1024 &&
        ((bytes[0] == 0xff && bytes[1] == 0xd8) || (bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G'));
}
