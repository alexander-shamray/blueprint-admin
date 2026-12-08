using System.Net;

namespace Admin.Host.Security;

/// <summary>
/// The loopback-only bind (spec §8), held against configuration as well as code: with <c>preferHostingUrls</c> true
/// Kestrel binds the hosting urls and drops the code's listener, and the documented launch makes the caller's directory
/// the content root, so an <c>appsettings.json</c> there could set both.
/// </summary>
public static class LoopbackBind
{
    /// <summary>
    /// The hosting keys that could widen the bind, added after every other source. <c>preferHostingUrls</c> is the one
    /// the bind rests on; the empty urls and ports are best effort, since the web host falls back to the <c>urls</c> it
    /// read while the builder was created, before this source existed.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string?> PinnedHostingKeys = new Dictionary<string, string?>
    {
        [WebHostDefaults.ServerUrlsKey] = "",
        [WebHostDefaults.HttpPortsKey] = "",
        [WebHostDefaults.HttpsPortsKey] = "",
        [WebHostDefaults.PreferHostingUrlsKey] = "false",
    };

    /// <summary>
    /// The bound addresses whose host is not a loopback one, read once the server has bound in case anything still
    /// widened it; empty is the only answer the console starts with.
    /// </summary>
    public static IReadOnlyList<string> NonLoopback(IEnumerable<string> addresses) =>
        [.. addresses.Where(address => !IsLoopback(address))];

    private static bool IsLoopback(string address)
    {
        string host = BindingAddress.Parse(address).Host.Trim('[', ']');

        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out IPAddress? ip) && IPAddress.IsLoopback(ip));
    }
}
