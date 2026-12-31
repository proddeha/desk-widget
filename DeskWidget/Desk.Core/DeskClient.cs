using System.Net;
using System.Net.Sockets;

namespace Desk.Core;

public interface IDeskLink
{
    /// <summary>Στέλνει μια εντολή. Null = δεν ήρθε σωστή απάντηση. Ακύρωση από τον καλούντα → OperationCanceledException.</summary>
    Task<DeskStatus?> SendAsync(string command, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Μιλάει με το ESP32 μέσα στο WiFi του σπιτιού.</summary>
public sealed class DeskClient : IDeskLink, IDisposable
{
    public const string DefaultHost = "grafeio.local";
    const string SetupNetworkIp = "192.168.4.1";   // το δικό του δίκτυο «Grafeio»: δεν φαίνεται από το WiFi του σπιτιού

    readonly HttpClient _http;
    string _host;
    string? _ip;          // η αναζήτηση του ονόματος .local αργεί, οπότε μετά την πρώτη απάντηση μιλάμε με την IP
    bool _useIp;

    public DeskClient(string? host = null)
    {
        _host = NormalizeHost(host) ?? DefaultHost;
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = ConnectIPv4Async,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,          // κάθε εντολή έχει το δικό της όριο
            MaxResponseContentBufferSize = 16 * 1024,
        };
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    public string Host => _host;

    /// <summary>Δέχεται όνομα ή IP, προαιρετικά με θύρα. False αν δεν είναι έγκυρη διεύθυνση.</summary>
    public bool TrySetHost(string? host)
    {
        if (NormalizeHost(host) is not { } h) return false;
        (_host, _ip, _useIp) = (h, null, false);
        return true;
    }

    public static string? NormalizeHost(string? host)
    {
        host = host?.Trim();
        if (string.IsNullOrEmpty(host)) return null;
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = host[7..];
        host = host.TrimEnd('/');
        if (!Uri.TryCreate($"http://{host}/", UriKind.Absolute, out var u)) return null;
        if (u.UserInfo.Length > 0 || u.PathAndQuery != "/" || u.Fragment.Length > 0) return null;
        return u.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 ? u.Authority : null;
    }

    public async Task<DeskStatus?> SendAsync(string command, TimeSpan timeout, CancellationToken ct)
    {
        var usedIp = _useIp && _ip is not null;
        var address = usedIp ? _ip! : _host;
        var hostAtStart = _host;
        DeskStatus? status = null;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(timeout);
            try
            {
                var json = await _http.GetStringAsync($"http://{address}/api/c?c={command}", limit.Token);
                status = DeskStatus.TryParse(json);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }   // άργησε
            catch (HttpRequestException) { }                                            // δεν βρέθηκε ή έκλεισε
        }
        if (hostAtStart != _host) return null;   // άλλαξε διεύθυνση στο μεταξύ: αυτή η απάντηση δεν μας αφορά

        if (status is null) _useIp = !usedIp && _ip is not null;   // την επόμενη φορά δοκίμασε την άλλη διεύθυνση
        else if (!_host.Contains(':') && status.Ip != SetupNetworkIp && IPAddress.TryParse(status.Ip, out var ip)
                 && ip.AddressFamily == AddressFamily.InterNetwork)
            (_ip, _useIp) = (status.Ip, true);
        return status;
    }

    static async ValueTask<Stream> ConnectIPv4Async(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        // Μόνο IPv4: το ESP32 δεν έχει IPv6 και η αναμονή για διεύθυνση IPv6 κρατάει δευτερόλεπτα
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, ct);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    public void Dispose() => _http.Dispose();
}
