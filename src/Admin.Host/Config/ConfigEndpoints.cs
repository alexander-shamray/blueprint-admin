using Microsoft.Extensions.Options;

namespace Admin.Host.Config;

public static class ConfigEndpoints
{
    public static IEndpointRouteBuilder MapConfig(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/config",
            (IOptions<AdminOptions> options, RepoPaths paths) =>
            {
                AdminOptions o = options.Value;

                return TypedResults.Ok(new ConfigView(
                    paths.BackendDir,
                    paths.FrontendDir,
                    paths.ComposeFile,
                    o.FakePlatform,
                    new UrlsView(
                        o.GatewayUrl,
                        o.CatalogUrl,
                        o.OrderingUrl,
                        o.BffUrl,
                        o.InventoryUrl,
                        o.PaymentsUrl,
                        o.PaymentSimulatorUrl,
                        o.CarrierSimulatorUrl,
                        o.KeycloakUrl,
                        o.GrafanaUrl,
                        o.ClientUrl)));
            });

        app.MapGet(
            "/api/manifest",
            (StackServices stack, IOptions<AdminOptions> options) =>
                TypedResults.Ok(ManifestView.Of(stack, options.Value)));

        return app;
    }
}

/// <summary>
/// What became of the adopter's manifest at start (adopter manifest design §7): <see cref="State"/> is <c>absent</c>,
/// <c>loaded</c> or <c>refused</c>; a loaded one's rows per table and scenarios, each with what §5.8 found in it
/// (§6.2), and every check a refused one failed. Nothing in it is a secret, so all of it goes whole.
/// </summary>
public sealed record ManifestView(
    string State,
    string? Path,
    ManifestCounts Counts,
    IReadOnlyList<string> Errors,
    IReadOnlyList<ManifestProcessView> Processes,
    string? Name,
    string? Owner,
    IReadOnlyList<ManifestScenario> Scenarios)
{
    public static ManifestView Of(StackServices stack, AdminOptions options)
    {
        ManifestLoad load = stack.Manifest;

        return new(
            load.State.ToString().ToLowerInvariant(),
            load.Path,
            new ManifestCounts(
                load.Services.Count,
                load.Queues.Count,
                load.Routes.Count,
                load.Spans.Count,
                load.Processes.Count,
                load.Scenarios.Count),
            load.Errors,
            [.. stack.Processes.Select(p => new ManifestProcessView(
                p.Name,
                p.Service,
                stack.ProcessUrl(p, options),
                p.Key,
                p.Owner))],
            load.Name,
            load.Owner,
            load.Scenarios);
    }
}

/// <summary>Rows per table a loaded manifest added; all 0 for an absent or a refused one.</summary>
public sealed record ManifestCounts(int Services, int Queues, int Routes, int Spans, int Processes, int Scenarios);

/// <summary>
/// A loaded manifest's process, which the Scenario screen's process strip reads (§6.1, §12): <see cref="Url"/> is the
/// absolute URL of its read, its one segment <c>{id}</c> left for the strip to fill with the run's order id (§4.6).
/// </summary>
public sealed record ManifestProcessView(string Name, string Service, string Url, string Key, string Owner);

public sealed record ConfigView(
    string BackendDir,
    string FrontendDir,
    string ComposeFile,
    bool FakePlatform,
    UrlsView Urls);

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
