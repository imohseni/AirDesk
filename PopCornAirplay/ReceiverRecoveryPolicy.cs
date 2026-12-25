namespace PopCornAirplay;

internal static class ReceiverRecoveryPolicy
{
    private static readonly TimeSpan[] delays =
    {
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(30)
    };

    public static TimeSpan DelayForAttempt(int attempt) =>
        delays[Math.Clamp(attempt, 0, delays.Length - 1)];
}
