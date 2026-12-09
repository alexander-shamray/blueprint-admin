using Microsoft.Extensions.Options;

namespace Admin.Host.Config;

public static class ConfigEndpoints
{
    public static IEndpointRouteBuilder MapConfig(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/config", (IOptions<AdminOptions> options, RepoPaths paths) =>
        {
            AdminOptions o = options.Value;

            return TypedResults.Ok(new ConfigView(
                paths.BackendDir,
                paths.FrontendDir,
                paths.ComposeFile,
                o.FakePlatform,
                new UrlsView(
                    o.GatewayUrl, o.CatalogUrl, o.OrderingUrl, o.BffUrl, o.InventoryUrl, o.PaymentsUrl, o.PaymentSimulatorUrl,
                    o.CarrierSimulatorUrl, o.KeycloakUrl, o.GrafanaUrl, o.ClientUrl)));
        });

        app.MapGet("/api/manifest", (StackServices stack, IOptions<AdminOptions> options) =>
            TypedResults.Ok(ManifestView.Of(stack, options.Value)));

        return app;
    }
}

/// <summary>
/// What became of the adopter's manifest at start (adopter manifest design §7): <see cref="State"/> is
/// <c>absent</c>, <c>loaded</c> or <c>refused</c>; <see cref="Counts"/> holds the rows per table a loaded one
/// added, and <see cref="Errors"/> every check a refused one failed. Nothing in it is a secret, so both go whole.
/// <see cref="Processes"/> is how the Scenario screen's process strip learns what to read (§6.1, §12): each loaded
/// process with the URL its read is sent to, empty for an absent or a refused manifest.
/// </summary>
public sealed record ManifestView(
    string State,
    string? Path,
    ManifestCounts Counts,
    IReadOnlyList<string> Errors,
    IReadOnlyList<ManifestProcessView> Processes)
{
    public static ManifestView Of(StackServices stack, AdminOptions options)
    {
        ManifestLoad load = stack.Manifest;

        return new(
            load.State.ToString().ToLowerInvariant(),
            load.Path,
            new ManifestCounts(
                load.Services.Count, load.Queues.Count, load.Routes.Count, load.Spans.Count, load.Processes.Count),
            load.Errors,
            [.. stack.Processes.Select(p => new ManifestProcessView(
                p.Name, p.Service, stack.ProcessUrl(p, options), p.Key, p.Owner))]);
    }
}

/// <summary>Rows per table a loaded manifest added; all 0 for an absent or a refused one.</summary>
public sealed record ManifestCounts(int Services, int Queues, int Routes, int Spans, int Processes);

/// <summary>
/// A manifest process as the strip reads it: <see cref="Url"/> is the absolute URL of its read, its one segment
/// <c>{id}</c> left for the strip to fill with the run's order id (adopter manifest design §4.6).
/// </summary>
public sealed record ManifestProcessView(string Name, string Service, string Url, string Key, string Owner);

public sealed record ConfigView(string BackendDir, string FrontendDir, string ComposeFile, bool FakePlatform, UrlsView Urls);

public sealed record UrlsView(
    string Gateway,
    string Catalog,
    string Ordering,
    string Bff,
    string Inventory,
    string Payments,
    string PaymentSimulator,
    string CarrierSimulator,
    string Keycloak,
    string Grafana,
    string Client);
