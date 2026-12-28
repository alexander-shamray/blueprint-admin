using Admin.Host.Config;
using Microsoft.Extensions.Options;

namespace Admin.Host.Stack;

/// <summary>
/// One surface's answer. <see cref="Published"/> is false when the stack runs on the stress override with the service's host
/// port taken away (<see cref="StressRunService.MarkUnpublished"/>): <see cref="Up"/> is then false and says nothing about the
/// service, only that its configured URL has nothing behind it on that profile.
/// </summary>
public sealed record Reachability(string Name, string Url, bool Up, int? Status, bool Published = true);

/// <summary>
/// Whether each HTTP surface on the workstation answers. A refused connection
/// is <c>Up = false</c> with no status; a 503 from a readiness check is
/// <c>Up = false</c> with the status, because the two mean different things
/// on the Stack screen.
/// </summary>
public sealed class PlatformProbe(HttpClient http, IOptions<AdminOptions> options, StackServices? services = null)
{
    private static readonly TimeSpan PerTarget = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The surfaces probed beside the services. The store's own status route and the edge's health route are the ones
    /// their Compose healthchecks call (blueprint-backend deploy/compose/infrastructure.yml), so Up that leaves either
    /// unready reads down here too.
    /// </summary>
    internal static readonly (string Name, Func<AdminOptions, string> Url)[] Surfaces =
    [
        ("object-store", o => Join(o.ObjectStoreUrl, "/status")),
        ("image-edge", o => Join(o.ImageEdgeUrl, "/healthz")),
        ("keycloak", o => Join(o.KeycloakUrl, $"/realms/{o.Realm}")),
        ("grafana", o => Join(o.GrafanaUrl, "/api/health")),
        ("client", o => Join(o.ClientUrl, "/")),
    ];

    public async Task<IReadOnlyList<Reachability>> ProbeAsync(CancellationToken cancellationToken)
    {
        AdminOptions o = options.Value;

        (string Name, string Url)[] targets =
        [
            .. (services ?? StackServices.Platform).WithUrl.Select(s => (s.Name, Join(s.Url!(o), "/health/ready"))),
            .. Surfaces.Select(s => (s.Name, s.Url(o))),
        ];

        return await Task.WhenAll(targets.Select(t => ProbeOneAsync(t.Name, t.Url, cancellationToken)));
    }

    // Configured base URLs may end in a slash; a doubled slash is a different route.
    private static string Join(string baseUrl, string path) => baseUrl.TrimEnd('/') + path;

    private async Task<Reachability> ProbeOneAsync(string name, string url, CancellationToken cancellationToken)
    {
        // The URLs are configurable: one that is not absolute http(s), such as
        // localhost:5000, is that target down rather than an exception that
        // Task.WhenAll would turn into a 500 for the whole Stack screen.
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new Reachability(name, url, false, null);
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PerTarget);

        try
        {
            using HttpResponseMessage response = await http.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            return new Reachability(name, url, response.IsSuccessStatusCode, (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The linked token fired from CancelAfter, not from the caller: a
            // genuine per-target timeout, reported as down. If the caller's own
            // token is what cancelled, let it propagate as cancellation instead.
            return new Reachability(name, url, false, null);
        }
        catch (HttpRequestException)
        {
            return new Reachability(name, url, false, null);
        }
    }
}
