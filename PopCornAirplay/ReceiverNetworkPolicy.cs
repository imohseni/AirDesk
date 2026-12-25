namespace PopCornAirplay;

public sealed record NetworkAddressEntry(string InterfaceId, string Address, int PrefixLength, string Gateways);

public static class ReceiverNetworkPolicy
{
    public static string Snapshot(IEnumerable<NetworkAddressEntry> addresses) => string.Join("\n",
        addresses.OrderBy(address => address.InterfaceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(address => address.Address, StringComparer.OrdinalIgnoreCase)
            .ThenBy(address => address.PrefixLength)
            .ThenBy(address => address.Gateways, StringComparer.OrdinalIgnoreCase)
            .Select(address => $"{address.InterfaceId}|{address.Address}/{address.PrefixLength}|{address.Gateways}"));

    public static bool ShouldRestart(string previous, string current, bool receiverWanted) =>
        receiverWanted && !StringComparer.Ordinal.Equals(previous, current);
}
