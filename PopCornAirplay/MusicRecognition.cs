using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PopCornAirplay;

public record RecognitionMatch(TrackInfo Track, double? Position);
public sealed class RecognitionServiceException(string message) : Exception(message) { }

// Audio is sent only after an explicit choice in the recognition dialog.
public sealed class MusicRecognition
{
    public const int SampleRate = 11025, ClipSeconds = 12, ClipBytes = SampleRate * ClipSeconds * 2;
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 1024 * 1024 };
    private readonly HttpClient http;
    public MusicRecognition(HttpClient? http = null) => this.http = http ?? Shared;

    public static byte[] Wave(byte[] pcm) {
        if (pcm.Length != ClipBytes) throw new ArgumentException("Invalid audio sample length.", nameof(pcm));
        byte[] wave = new byte[44 + pcm.Length];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wave, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), 36 + pcm.Length);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wave, 8);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(28), SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(34), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wave, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), pcm.Length);
        pcm.CopyTo(wave, 44);
        return wave;
    }

    public async Task<RecognitionMatch?> IdentifyAsync(byte[] pcm, string token, CancellationToken ct) {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "api_token");
        using var audio = new ByteArrayContent(Wave(pcm));
        audio.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "sample.wav");
        using var response = await http.PostAsync("https://api.audd.io/", form, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("status", out var status) || status.GetString() != "success") {
            int code = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("error_code", out var number) && number.TryGetInt32(out int value) ? value : 0;
            throw new RecognitionServiceException(code switch {
                900 or 901 or 903 => "AudD token is invalid or the shared demo limit has been reached.",
                902 or 904 or 905 => "AudD request limit reached or the current plan does not allow this request.",
                _ => "AudD rejected the audio sample. Check the token and service limits."
            });
        }
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) return null;
        string Field(string name) => result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        string title = Field("title"), artist = Field("artist");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;
        return new(new TrackInfo(title, artist, Field("album")), ParseTimecode(Field("timecode")));
    }

    public static double? ParseTimecode(string value) {
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return null;
        int[] n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        if (n[^1] >= 60 || (n.Length == 3 && n[1] >= 60)) return null;
        double seconds = n.Length == 2 ? n[0] * 60.0 + n[1] : n[0] * 3600.0 + n[1] * 60.0 + n[2];
        return seconds <= 86400 ? seconds : null;
    }
}
