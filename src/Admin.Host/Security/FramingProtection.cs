namespace Admin.Host.Security;

/// <summary>
/// Forbids any page, on any site, from framing the console (spec §8), on every response the application produces: a
/// frame's own calls are same-origin, so <see cref="LoopbackOriginGuard"/> cannot tell them apart.
/// <c>X-Content-Type-Options</c> rides along so a served file is only what its type says.
/// </summary>
public static class FramingProtection
{
    public static IApplicationBuilder UseFramingProtection(
        this IApplicationBuilder app,
        ContentSecurityPolicy policy) =>
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                Apply(context.Response, policy);

                return Task.CompletedTask;
            });

            return next(context);
        });

    private static void Apply(HttpResponse response, ContentSecurityPolicy policy)
    {
        IHeaderDictionary headers = response.Headers;
        headers.ContentSecurityPolicy = policy.Header;
        headers.XFrameOptions = "DENY";
        headers.XContentTypeOptions = "nosniff";
    }
}
