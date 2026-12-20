using System.Net;
using System.Net.Sockets;

namespace RagWindowsSetup;

// Kestrel's local listener is IPv4. Keep localhost as the HTTP/SSPI target,
// but never wait for an IPv6 connection or resolve a different network host.
internal static class LocalHealthClient
{
    public static HttpClient Create(int port)
    {
        if (port is < 1024 or > 65535 or 5079) throw new ArgumentOutOfRangeException(nameof(port));
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            Credentials = CredentialCache.DefaultCredentials,
            ConnectCallback = async (context, cancellation) =>
            {
                if (!string.Equals(context.DnsEndPoint.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                    || context.DnsEndPoint.Port != port
                    || context.InitialRequestMessage.RequestUri is not { Scheme: "http", UserInfo.Length: 0 })
                    throw new HttpRequestException("Destino no autorizado para la comprobación local.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
    }
}
