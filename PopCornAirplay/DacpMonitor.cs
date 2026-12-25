using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace PopCornAirplay;

public record DacpStatus(TrackInfo? Track, double? Position, double? Duration, bool? Playing);

public static class DacpProtocol
{
    private static ushort U16(byte[] b, int p) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p, 2));
    private static uint U32(byte[] b, int p) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p, 4));

    public static DacpStatus? ParseStatus(byte[] data) {
        if (data.Length < 8 || Encoding.ASCII.GetString(data, 0, 4) != "cmst" || U32(data, 4) != data.Length - 8) return null;
        string title = "", artist = "", album = "";
        uint? remaining = null, duration = null; bool? playing = null; uint? status = null;
        for (int p = 8; p < data.Length;) {
            if (data.Length - p < 8) return null;
            string tag = Encoding.ASCII.GetString(data, p, 4); uint size = U32(data, p + 4); p += 8;
            if (size > data.Length - p) return null;
            int n = (int)size;
            if (tag is "cann" or "cana" or "canl" && n <= 4096) {
                string value = Encoding.UTF8.GetString(data, p, n).Trim('\0', ' ');
                if (tag == "cann") title = value; else if (tag == "cana") artist = value; else album = value;
            } else if (tag is "cant" or "cast" or "mstt" && n == 4) {
                uint value = U32(data, p);
                if (tag == "cant") remaining = value; else if (tag == "cast") duration = value; else status = value;
            } else if (tag == "caps" && (n == 1 || n == 4)) {
                uint state = n == 4 ? U32(data, p) : data[p];
                playing = state switch { 4 => true, 2 or 3 => false, _ => null };
            }
            p += n;
        }
        if (status != null && status != 200) return null;
        double? length = duration is > 0 and <= 86400000 ? duration.Value / 1000.0 : null;
        double? position = length.HasValue && remaining.HasValue && remaining.Value <= duration
            ? length.Value - remaining.Value / 1000.0 : null;
        return new(string.IsNullOrWhiteSpace(title) ? null : new(title, artist, album), position, length, playing);
    }

    public static byte[] ServiceQuery(string id) {
        if (id.Length is < 1 or > 32 || !id.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid DACP ID");
        var bytes = new List<byte>(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (string label in new[] { "iTunes_Ctrl_" + id, "_dacp", "_tcp", "local" }) {
            bytes.Add((byte)label.Length); bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }
        bytes.AddRange(new byte[] { 0, 0, 33, 0x80, 1 }); // SRV, unicast response requested
        return bytes.ToArray();
    }

    private static string ReadName(byte[] data, ref int offset) {
        int p = offset, end = -1; var labels = new List<string>(); var visited = new HashSet<int>();
        while (true) {
            if (p >= data.Length || !visited.Add(p) || visited.Count > 128) throw new FormatException();
            int n = data[p++];
            if (n == 0) { offset = end < 0 ? p : end; return string.Join('.', labels); }
            if ((n & 0xc0) == 0xc0) {
                if (p >= data.Length) throw new FormatException();
                if (end < 0) end = p + 1;
                p = ((n & 63) << 8) | data[p]; continue;
            }
            if (n > 63 || n > data.Length - p) throw new FormatException();
            labels.Add(Encoding.UTF8.GetString(data, p, n)); p += n;
        }
    }

    public static int? ServicePort(byte[] data, string id) {
        try {
            if (data.Length < 12 || (U16(data, 2) & 0x8000) == 0) return null;
            int questions = U16(data, 4), records = U16(data, 6) + U16(data, 8) + U16(data, 10), p = 12;
            if (questions > 64 || records > 512) return null;
            for (int i = 0; i < questions; i++) { _ = ReadName(data, ref p); if (p > data.Length - 4) return null; p += 4; }
            string expected = "iTunes_Ctrl_" + id + "._dacp._tcp.local";
            for (int i = 0; i < records; i++) {
                string name = ReadName(data, ref p);
                if (p > data.Length - 10) return null;
                int type = U16(data, p), size = U16(data, p + 8); p += 10;
                if (size > data.Length - p) return null;
                if (type == 33 && size >= 7 && name.Equals(expected, StringComparison.OrdinalIgnoreCase)) {
                    int port = U16(data, p + 4); return port > 0 ? port : null;
                }
                p += size;
            }
        } catch (FormatException) { }
        return null;
    }
}

// Uses only the connected AirPlay sender's address. The remote token never leaves
// that address and is never written to logs or disk.
public sealed class DacpMonitor
{
    private readonly Func<IPAddress, string, CancellationToken, Task<int?>> discover;
    public DacpMonitor(Func<IPAddress, string, CancellationToken, Task<int?>>? discover = null) => this.discover = discover ?? DiscoverAsync;
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) {
        Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 65536
    };

    private static async Task<int?> DiscoverAsync(IPAddress peer, string id, CancellationToken ct) {
        if (peer.AddressFamily != AddressFamily.InterNetwork) return null;
        using var route = new UdpClient(AddressFamily.InterNetwork);
        route.Connect(peer, 5353);
        var local = ((IPEndPoint)route.Client.LocalEndPoint!).Address;
        using var udp = new UdpClient(new IPEndPoint(local, 0));
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        byte[] query = DacpProtocol.ServiceQuery(id);
        await udp.SendAsync(query, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353), ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try {
            while (true) {
                var reply = await udp.ReceiveAsync(timeout.Token);
                if (!reply.RemoteEndPoint.Address.Equals(peer)) continue;
                int? port = DacpProtocol.ServicePort(reply.Buffer, id);
                if (port.HasValue) return port;
            }
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task RunAsync(IPAddress peer, string id, string token, Action<DacpStatus> update,
        Action<bool> availability, CancellationToken ct) {
        if (id.Length is < 1 or > 32 || !id.All(Uri.IsHexDigit) || token.Length is < 1 or > 16 || !token.All(char.IsAsciiDigit)) return;
        bool? available = null;
        while (!ct.IsCancellationRequested) {
            try {
                int? port = await discover(peer, id, ct);
                if (port.HasValue) {
                    while (!ct.IsCancellationRequested) {
                        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{peer}:{port}/ctrl-int/1/playstatusupdate?revision-number=0");
                        request.Headers.Add("Active-Remote", token);
                        using var response = await Http.SendAsync(request, ct);
                        if (!response.IsSuccessStatusCode) break;
                        var status = DacpProtocol.ParseStatus(await response.Content.ReadAsByteArrayAsync(ct));
                        if (status == null) break;
                        if (available != true) { available = true; availability(true); }
                        update(status);
                        await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    }
                }
            } catch (Exception ex) when (ex is SocketException or HttpRequestException or IOException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested) { }
            if (ct.IsCancellationRequested) break;
            if (available != false) { available = false; availability(false); }
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }
}
