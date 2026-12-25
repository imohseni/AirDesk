namespace PopCornAirplay;

internal readonly record struct AirPlayStage(string Method, string Route, int Status)
{
    public static bool TryParse(string line, out AirPlayStage stage)
    {
        stage = default;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "POPCORNAIRPLAY_STAGE" ||
            !int.TryParse(parts[3], out int status) || status is < 100 or >= 600)
            return false;
        stage = new AirPlayStage(parts[1], parts[2], status);
        return true;
    }
}
