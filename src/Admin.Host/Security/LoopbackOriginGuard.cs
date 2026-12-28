using Admin.Host.Assistant;

namespace Admin.Host.Security;

/// <summary>
/// Refuses <c>/api</c> requests the console's own page did not send, by <c>Origin</c> and <c>Sec-Fetch-Site</c>, and
/// holds one <see cref="PhoneAccess.Covers"/> takes to that class's list (spec §8). One with neither header (curl,
/// tests) passes. Host filtering on <see cref="LoopbackHosts"/> closes DNS rebinding.
/// </summary>
public static class LoopbackOriginGuard
{
    public static readonly IReadOnlyList<string> LoopbackHosts = ["127.0.0.1", "localhost", "[::1]"];

    public static IApplicationBuilder UseLoopbackOriginGuard(
        this IApplicationBuilder app,
        PhoneAccess phone,
        AdminRedactor redactor) =>
        app.Use(async (context, next) =>
        {
            if (phone.Covers(context.Request))
            {
                if (phone.Refusal(context) is { } refusal)
                {
                    await RefuseAsync(context, "Refused at the phone's address", refusal);

                    return;
                }

                await PhoneAccess.RedactedAsync(context, next, redactor.Redact);

                return;
            }

            if (context.Request.Path.StartsWithSegments("/api") && IsCrossSite(context.Request))
            {
                await RefuseAsync(
                    context,
                    "Cross-site request refused",
                    "The console's API answers its own page, not another site or an opened address.");

                return;
            }

            await next(context);
        });

    private static Task RefuseAsync(HttpContext context, string title, string detail) =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: title, detail: detail)
            .ExecuteAsync(context);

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
