namespace Admin.Host.Api;

/// <summary>
/// The gateway's edge policy per route. Owner: blueprint-backend
/// <c>src/Gateway/Gateway.Api/appsettings.json</c>, <c>ReverseProxy:Routes</c>. The drift gate reads
/// that file against this table, both ways (tests/Admin.Host.Tests/Drift/GatewayDriftTests.cs).
/// </summary>
public static class GatewayRoutes
{
    public const string NoRoute = "no gateway route";

    /// <summary>A call straight to a host's own port, such as <c>/health/ready</c>, which is anonymous on every host.</summary>
    public const string Direct = "direct, anonymous";

    // Method null is "any method". A prefix ends in '/' (a catch-all route) so /api/v1/catalogue does not match
    // /api/v1/catalog; a path with no trailing '/' is a route with no catch-all and matches only itself, a segment in
    // braces standing for any one segment, or for a Guid where it says ':guid'. The first row that matches wins, so an
    // exact path sits above the prefix it would otherwise fall under.
    internal static readonly (string? Method, string Prefix, string Policy)[] Routes =
    [
        ("GET", "/api/v1/catalog/products/mine/", "authenticated"),
        ("GET", "/api/v1/payments/{orderId}/action", "authenticated"),
        ("POST", "/api/v1/payments/{orderId:guid}/refunds", "payments:admin"),
        ("GET", "/api/v1/payments/channels", "authenticated"),
        ("GET", "/api/v1/catalog/", "anonymous"),
        ("POST", "/api/v1/catalog/", "authenticated"),
        ("PUT", "/api/v1/catalog/", "authenticated"),
        (null, "/api/v1/orders/", "authenticated"),
        (null, "/api/v1/cart/", "authenticated"),
        ("GET", "/api/v1/visitor-cart/", "anonymous"),
        ("PUT", "/api/v1/visitor-cart/", "anonymous"),
        ("DELETE", "/api/v1/visitor-cart/", "anonymous"),
        ("POST", "/api/v1/visitor-cart", "anonymous"),
        ("GET", "/api/v1/shared-cart", "anonymous"),
        (null, "/api/v1/packing/", "orders:fulfil"),
        (null, "/api/v1/inventory/", "inventory:admin"),
        ("GET", "/api/v1/payments/", "payments:admin"),
        ("GET", "/api/v1/receipts/{orderId}", "authenticated"),
        (null, "/api/v1/exchange/", "exchange:admin"),
        ("POST", "/api/v1/privacy/erasure-requests/mine", "authenticated"),
        (null, "/api/v1/privacy/", "privacy:erase"),
        (null, "/bff/v1/", "authenticated"),
    ];

    /// <summary>The row a gateway route copies: the path up to its catch-all, or the whole path when it has none.</summary>
    internal static string PrefixOf(string routePath)
    {
        int catchAll = routePath.IndexOf("{*", StringComparison.Ordinal);

        return catchAll < 0 ? routePath : routePath[..catchAll];
    }

    /// <summary>
    /// The policy of the first of <paramref name="routes"/> that matches, or <see cref="NoRoute"/>. The console's
    /// readers pass <c>StackServices.Routes</c>, these rows then a loaded manifest's (adopter manifest design §6).
    /// </summary>
    public static string PolicyFor(
        string method,
        string gatewayPath,
        IEnumerable<(string? Method, string Prefix, string Policy)> routes)
    {
        foreach ((string? routeMethod, string prefix, string policy) in routes)
        {
            if ((routeMethod is null || routeMethod == method) && Matches(prefix, gatewayPath))
            {
                return policy;
            }
        }

        return NoRoute;
    }

    /// <summary>Whether a path falls under a row: under its prefix for a catch-all, the row itself if exact.</summary>
    internal static bool Matches(string row, string gatewayPath)
    {
        string path = gatewayPath.EndsWith('/') ? gatewayPath : gatewayPath + "/";

        return row.EndsWith('/') ? path.StartsWith(row, StringComparison.OrdinalIgnoreCase) : IsExactly(row, path);
    }

    /// <summary>
    /// Whether a path is the one an exact row names, segment by segment, where a braced segment takes any one its
    /// constraint allows.
    /// </summary>
    private static bool IsExactly(string row, string path)
    {
        string[] wanted = row.Split('/');
        string[] given = path.TrimEnd('/').Split('/');

        return wanted.Length == given.Length && wanted.Zip(given).All(pair => pair.First.StartsWith('{')
            ? Takes(pair.First, pair.Second)
            : string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An OpenAPI path's own parameter, <c>{orderId}</c>, stands for a value the constraint allows.</summary>
    private static bool Takes(string parameter, string segment) =>
        parameter.EndsWith(":guid}", StringComparison.Ordinal)
            ? segment.StartsWith('{') || Guid.TryParse(Uri.UnescapeDataString(segment), out _)
            : segment.Length > 0;
}
