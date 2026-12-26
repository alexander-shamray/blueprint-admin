namespace Admin.Host.Security;

/// <summary>
/// Refuses <c>/api</c> requests the console's own page did not send (spec §8): one whose <c>Origin</c> is another's, or
/// whose <c>Sec-Fetch-Site</c> is not <c>same-origin</c>, <c>none</c> included, which a link opened from a mail sends.
/// One with neither header (curl, tests) passes. Host filtering on <see cref="LoopbackHosts"/> closes DNS rebinding.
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
