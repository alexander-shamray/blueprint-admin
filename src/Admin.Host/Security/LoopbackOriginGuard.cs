namespace Admin.Host.Security;

/// <summary>
/// Refuses <c>/api</c> requests that a page on another site made the browser send.
/// Binding loopback and setting no CORS headers (spec §8) only stops such a page
/// reading responses: a plain <c>&lt;form method=post&gt;</c> is a simple request
/// and still reaches a body-less endpoint such as <c>POST /api/stack/backend/up</c>.
/// So a request whose <c>Origin</c> names anything but a loopback host, or whose
/// <c>Sec-Fetch-Site</c> is anything but <c>same-origin</c>, is a 403
/// before any endpoint runs: <c>same-site</c> is a page on another port of the same
/// host, which a loopback Origin alone would admit, and <c>none</c> is a navigation no
/// page began, which a link opened from a mail or a chat makes, wherever it redirects:
/// several reads start a process or mint a token. A request with neither header
/// (curl, tests) passes, and so does the dev server, whose proxy forwards the
/// browser's own <c>same-origin</c>. DNS rebinding is the other half
/// and is closed by host filtering, pinned to <see cref="LoopbackHosts"/> in Program.cs.
/// </summary>
public static class LoopbackOriginGuard
{
    public static readonly IReadOnlyList<string> LoopbackHosts = ["127.0.0.1", "localhost", "[::1]"];

    public static IApplicationBuilder UseLoopbackOriginGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") && IsCrossSite(context.Request))
            {
                await TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Cross-site request refused",
                    detail: "The console's API answers its own page, not another site or an opened address.")
                    .ExecuteAsync(context);

                return;
            }

            await next(context);
        });

    private static bool IsCrossSite(HttpRequest request)
    {
        string site = request.Headers["Sec-Fetch-Site"].ToString();

        if (site.Length > 0 && !string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string origin = request.Headers.Origin.ToString();

        if (origin.Length == 0)
        {
            return false;
        }

        // With no Sec-Fetch-Site, a page on another loopback port is told apart by Origin alone (spec §8).
        return site.Length > 0 ? !IsLoopbackOrigin(origin) : !IsOwnOrigin(origin, request);
    }

    private static bool IsOwnOrigin(string origin, HttpRequest request) =>
        IsLoopbackOrigin(origin)
        && Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
        && string.Equals(uri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == (request.Host.Port ?? DefaultPort(request.Scheme));

    private static int DefaultPort(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80;

    private static bool IsLoopbackOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && LoopbackHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
}
