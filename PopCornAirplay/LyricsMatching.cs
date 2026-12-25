using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PopCornAirplay;

public record LyricsCandidate(LyricsResult Result, double Duration, double Score, bool Exact, bool Local = false)
{
    public string Heading => $"{Result.Track.Title} — {Result.Track.Artist}";
    public string Details => string.Join("  ·  ", new[] { Result.Track.Album,
        Duration > 0 ? $"{(int)Duration / 60}:{(int)Duration % 60:00}" : "",
        Result.Synced.Length > 0 ? "Synced" : "Text only", Local ? "Local" : "Online" }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Preview => string.Join("  /  ", (Result.Plain.Length > 0 ? Result.Plain :
        string.Join("\n", LrcParser.Parse(Result.Synced).Select(l => l.Text)))
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(2));
}

public static class LyricsMatching
{
    private static readonly Regex Promo = new(@"[\(\[\{][^\)\]\}]*\b(?:official|lyrics?|audio|video|visuali[sz]er|hd|4k|mv)\b[^\)\]\}]*[\)\]\}]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FileTag = new(@"\s*[\(\[\{](?:\d{2,4}\s*(?:kbps|k)?|(?:mp3|aac|flac|hq|lossless|stereo|www\.[^\]\)\}]+))[\)\]\}]\s*|\.(?:mp3|m4a|aac|flac|wav|ogg)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Words = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);

    public static string Clean(string? value) => FileTag.Replace(Promo.Replace(value ?? "", " "), " ").Trim();
    public static string Fold(string? value)
    {
        var sb = new StringBuilder();
        foreach (char c in (value ?? "").Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c == '\u200c' || c == '\u200d') continue;
            sb.Append(c switch { 'ي' or 'ى' => 'ی', 'ك' => 'ک', _ => char.ToLowerInvariant(c) });
        }
        return string.Join(" ", Words.Matches(sb.ToString()).Select(m => m.Value));
    }
    private static HashSet<string> Tokens(string s) => Fold(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (Fold(a) == Fold(b)) return 1;
        var x = Tokens(a); var y = Tokens(b);
        if (x.Count == 0 || y.Count == 0) return 0;
        int common = x.Intersect(y).Count();
        double tokenScore = 2.0 * common / (x.Count + y.Count);
        string left = Fold(a), right = Fold(b);
        if (left.Length > 128 || right.Length > 128) return tokenScore;
        int[] row = Enumerable.Range(0, right.Length + 1).ToArray();
        for (int i = 1; i <= left.Length; i++) {
            int diagonal = row[0]; row[0] = i;
            for (int j = 1; j <= right.Length; j++) {
                int old = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j-1] + 1), diagonal + (left[i-1] == right[j-1] ? 0 : 1));
                diagonal = old;
            }
        }
        double editScore = 1 - row[^1] / (double)Math.Max(1, Math.Max(left.Length, right.Length));
        return Math.Max(tokenScore, editScore >= .72 ? editScore : 0);
    }
    public static bool Exact(TrackInfo input, TrackInfo candidate) =>
        Fold(input.Title).Length > 0 && Fold(input.Artist).Length > 0 &&
        SearchTitle(input) == input.Title.Trim() && Clean(input.Title) == input.Title.Trim() &&
        SearchTitle(candidate) == candidate.Title.Trim() && Clean(candidate.Title) == candidate.Title.Trim() &&
        Fold(input.Title) == Fold(candidate.Title) && Fold(input.Artist) == Fold(candidate.Artist);

    public static double Score(TrackInfo input, TrackInfo candidate, double duration, double candidateDuration)
    {
        string title = Clean(input.Title), artist = Clean(input.Artist);
        string targetTitle = Clean(candidate.Title), targetArtist = Clean(candidate.Artist);
        double titleScore = Similarity(title, targetTitle);
        double artistScore = Similarity(artist, targetArtist);
        // AirPlay titles and filenames sometimes contain both the artist and the title.
        var combined = Tokens(title);
        var target = Tokens(targetTitle);
        var artistTokens = Tokens(targetArtist);
        if (target.Count > 0 && target.IsSubsetOf(combined))
        {
            titleScore = Math.Max(titleScore, 0.95);
            if (artistTokens.Count > 0 && artistTokens.IsSubsetOf(combined)) artistScore = Math.Max(artistScore, 0.9);
        }
        if (titleScore < 0.4) return 0;
        double score = 0.72 * titleScore + 0.23 * artistScore;
        // Search results can themselves contain filename prefixes and promotional tags.
        if (Clean(candidate.Title) != candidate.Title.Trim()) score -= .20;
        if (SearchTitle(candidate) != Clean(candidate.Title)) score -= .12;
        if (duration > 0 && candidateDuration > 0)
        {
            double delta = Math.Abs(duration - candidateDuration);
            score += delta <= 5 ? 0.05 : delta <= 15 ? 0.02 : -0.08;
        }
        if (!string.IsNullOrWhiteSpace(input.Album) && Fold(input.Album) == Fold(candidate.Album)) score += 0.04;
        return Math.Clamp(score, 0, 1);
    }

    public static string SearchTitle(TrackInfo track)
    {
        string title = Clean(track.Title);
        if (!string.IsNullOrWhiteSpace(track.Artist))
        {
            string artist = Regex.Escape(track.Artist.Trim());
            title = Regex.Replace(title, @"^\s*" + artist + @"(?:\s*[-–—:|_]\s*|\s+)|(?:\s*[-–—:|_]\s*|\s+)" + artist + @"\s*$", "", RegexOptions.IgnoreCase).Trim();
        }
        return title;
    }

    public static IEnumerable<string> SearchTerms(TrackInfo track)
    {
        string simple = SearchTitle(track);
        if (simple.Length > 0 && simple != track.Title) yield return (simple + " " + track.Artist).Trim();
        string cleaned = Clean(track.Title);
        if (cleaned != track.Title) yield return cleaned;
        var parts = Regex.Split(cleaned, @"\s+[-–—|]\s+");
        if (parts.Length == 2) yield return (parts[1] + " " + parts[0]).Trim();
        foreach (string part in parts)
            if (part.Length > 0 && part != track.Title && part != simple) yield return part.Trim();
        yield return (track.Title + " " + track.Artist).Trim();
        if (track.Artist.Length > 0) yield return Clean(track.Title);
    }
}
