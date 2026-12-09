using Admin.Host.Api;
using Admin.Host.Broker;
using Admin.Host.Trace;

namespace Admin.Host.Config;

/// <summary>
/// The services, queues, gateway routes and span rows the console operates: <see cref="PlatformServices.All"/>,
/// <see cref="PlatformQueues.Table"/>, <see cref="GatewayRoutes.Routes"/> and <see cref="SpanRecogniser.Table"/>, each
/// with a loaded manifest's rows (adopter manifest design §6), built once. Readers take these; drift tests the arrays.
/// </summary>
public sealed class StackServices
{
    /// <summary>The platform's rows alone, as with no manifest.</summary>
    public static readonly StackServices Platform = new(ManifestLoad.None);

    public StackServices(ManifestLoad manifest)
    {
        Manifest = manifest;
        All = [.. PlatformServices.All, .. manifest.Services];
        Queues = [.. PlatformQueues.Table, .. manifest.Queues];
        Routes = [.. GatewayRoutes.Routes, .. manifest.Routes];

        // The generic rows decide any process span, so a manifest's labels go before them and after the platform's.
        int generic = Array.FindLastIndex(SpanRecogniser.Table, rule => rule.Label is not null) + 1;
        Spans = [.. SpanRecogniser.Table[..generic], .. manifest.Spans, .. SpanRecogniser.Table[generic..]];
    }

    public ManifestLoad Manifest { get; }

    public IReadOnlyList<PlatformService> All { get; }

    /// <summary>The consumer queues; a manifest's carry the service that consumes them.</summary>
    public IReadOnlyList<PlatformQueue> Queues { get; }

    /// <summary>The gateway's routes, first match wins; a manifest's overlap no platform row (§5.4).</summary>
    public IReadOnlyList<(string? Method, string Prefix, string Policy)> Routes { get; }

    /// <summary>
    /// The span table, first match wins: a manifest's labels after the platform's and before its generic rows.
    /// </summary>
    public IReadOnlyList<SpanRule> Spans { get; }

    /// <summary>
    /// The processes the Scenario screen's strip reads: a loaded manifest's rows alone, in its order, since the
    /// platform has no compiled-in table of them (adopter manifest design §6).
    /// </summary>
    public IReadOnlyList<ManifestProcess> Processes => Manifest.Processes;

    /// <summary>The URL a process's read is sent to, by the service it names (§4.6).</summary>
    public string ProcessUrl(ManifestProcess process, AdminOptions options) =>
        process.UrlOf(All.First(s => s.Name == process.Service), options);

    /// <summary>The services with an HTTP surface of their own, which the probe, health and proxy reach.</summary>
    public IEnumerable<PlatformService> WithUrl => All.Where(s => s.Url is not null);

    /// <summary>The services whose OpenAPI document the API catalogue reads.</summary>
    public IEnumerable<PlatformService> WithOpenApi => All.Where(s => s.OpenApi);

    /// <summary>The row of a queue, or of the endpoint a parked queue belongs to; null where no row names it.</summary>
    public PlatformQueue? QueueOf(string queue)
    {
        string endpoint = ParkedQueues.EndpointOf(queue);

        return Queues.FirstOrDefault(q => q.Name == endpoint);
    }

    /// <summary>
    /// The queues a service consumes: a platform row's by the namespace its backend constant lives under, a manifest
    /// row's by the service it names.
    /// </summary>
    public IEnumerable<PlatformQueue> QueuesOf(PlatformService service) => Queues.Where(q => q.Service is null
        ? service.BackendNamespace.Length > 0
            && q.BackendSymbol.StartsWith(service.BackendNamespace + ".", StringComparison.Ordinal)
        : q.Service == service.Name);

    /// <summary>The edge policy the gateway applies to a method and path, from <see cref="Routes"/>.</summary>
    public string PolicyFor(string method, string gatewayPath) => GatewayRoutes.PolicyFor(method, gatewayPath, Routes);
}
