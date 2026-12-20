using System.Net;

namespace Rag.Web;

// Validate the original Host/Origin pair before normalization for existing endpoint
// guards. Only the literal local alias is admitted: no DNS lookup or proxy trust.
internal static class LocalRequestBoundary
{
    public static bool Admit(HttpContext http, string authority, bool admittedNetworkRequest)
    {
        var host = http.Request.Host.Value;
        var localPort = http.Connection.LocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var localAlias = !admittedNetworkRequest && string.Equals(host, "localhost:" + localPort, StringComparison.OrdinalIgnoreCase)
            && authority == "127.0.0.1:" + localPort
            && http.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local);
        var origin = http.Request.Headers.Origin.ToString();
        if ((!string.Equals(host, authority, StringComparison.Ordinal) && !localAlias)
            || !admittedNetworkRequest && (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
            || origin.Length != 0 && !string.Equals(origin, "http://" + host, localAlias ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || http.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site") return false;
        if (localAlias)
        {
            http.Request.Host = new HostString(authority);
            if (origin.Length != 0) http.Request.Headers.Origin = "http://" + authority;
        }
        return true;
    }
}
