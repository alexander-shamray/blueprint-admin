using System.Net;
using System.Net.Sockets;

namespace Admin.Host.Platform;

/// <summary>
/// Connects to a name by its IPv4 addresses first. Compose publishes on <c>127.0.0.1</c> only, and on Windows a connect
/// to a refused <c>::1</c> takes about two seconds, which is the whole of <c>PlatformProbe</c>'s deadline. The URL and
/// the <c>Host</c> header stay <c>localhost</c>, since Keycloak's issuer is what the backend validates.
/// </summary>
public static class Ipv4FirstConnect
{
    /// <summary>
    /// A handler for the host's clients. <paramref name="configure"/> sets the per-client options (redirects,
    /// cookies) that the shared handler does not.
    /// </summary>
    public static SocketsHttpHandler Handler(Action<SocketsHttpHandler>? configure = null)
    {
        // No proxy: HTTP_PROXY would otherwise take the realm passwords and every bearer token off loopback in clear
        // text.
        SocketsHttpHandler handler = new() { ConnectCallback = ConnectAsync, UseProxy = false };
        configure?.Invoke(handler);

        return handler;
    }

    /// <summary>The addresses with every IPv4 one first; each family keeps the order the resolver gave.</summary>
    public static IReadOnlyList<IPAddress> Order(IEnumerable<IPAddress> addresses) =>
        [.. addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)];

    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        IPAddress[] resolved = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
        Exception? last = null;

        // One after another with no timeout of its own, as the stock connect does: a black-holed IPv4 address holds it
        // until the caller's deadline. Every default target is loopback, where a connect is answered or refused.
        foreach (IPAddress address in Order(resolved))
        {
            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);

                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException e)
            {
                socket.Dispose();
                last = e;
            }
            catch
            {
                socket.Dispose();

                throw;
            }
        }

        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }
}
