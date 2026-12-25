using System.IO;

namespace PopCornAirplay;

internal static class ProductIdentity
{
    public const string Name = "PopCornAirplay";
    // The pre-v13 profile and instance lock must still be discoverable during upgrades.
    public const string PreviousName = "AirDesk";

    public static string ReceiverName(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return Name;
        if (!saved.StartsWith(PreviousName, StringComparison.OrdinalIgnoreCase)) return saved;
        string updated = Name + saved[PreviousName.Length..];
        return updated.Length <= 50 ? updated : saved;
    }

    public static void MigrateProfile(string root)
    {
        string previous = Path.Combine(root, PreviousName);
        string current = Path.Combine(root, Name);
        if (!Directory.Exists(previous) || Directory.Exists(current)) return;
        if ((File.GetAttributes(previous) & FileAttributes.ReparsePoint) != 0) return;
        Directory.Move(previous, current);
    }
}
