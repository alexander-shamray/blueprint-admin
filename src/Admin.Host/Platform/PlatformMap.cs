using Admin.Host.Api;
using Admin.Host.Broker;
using Admin.Host.Config;
using Microsoft.Extensions.Options;

namespace Admin.Host.Platform;

/// <summary>
/// A gateway route that reaches a service: the method (null for any), the path prefix and the edge policy, as
/// <see cref="StackServices.Routes"/> holds them.
/// </summary>
public sealed record MapRoute(string? Method, string Prefix, string Policy);

/// <summary>An exchange bound to a queue, with the routing key it matches, as the broker's <c>list_bindings</c> reports it.</summary>
public sealed record MapBinding(string Source, string RoutingKey);

/// <summary>
/// A queue a service consumes. <see cref="Messages"/> is the depth the broker reports, null when the broker does not
/// list the queue; <see cref="Parked"/> is <c>error</c> or <c>skipped</c> for a parked twin of the service's queue.
/// </summary>
public sealed record MapQueue(
    string Name,
    string Consumer,
    long? Messages,
    string? Parked,
    IReadOnlyList<MapBinding> Bindings);

/// <summary>
/// A service of <see cref="StackServices.All"/> with the routes that reach it and the queues it consumes.
/// </summary>
public sealed record MapService(
    string Name,
    string? Url,
    IReadOnlyList<MapRoute> Routes,
    IReadOnlyList<MapQueue> Queues);

/// <summary>
/// The platform seen from the running side. <see cref="Disagreements"/> are the places where what the broker reports and
/// what the console's tables copy from the code, or a loaded manifest adds, differ; the map shows them and resolves
/// none (spec §5.15).
/// </summary>
public sealed record PlatformMapView(
    bool BrokerReachable,
    string? Error,
    IReadOnlyList<MapService> Services,
    IReadOnlyList<string> Disagreements);

/// <summary>
/// Joins <see cref="StackServices.All"/>, <see cref="StackServices.Routes"/>, <see cref="StackServices.Queues"/> and
/// the broker's queue and binding listings (through <see cref="BrokerService"/>, never the management API) into one
/// view, at request time. It keeps no list of its own.
/// </summary>
public sealed class PlatformMapService(BrokerService broker, IOptions<AdminOptions> options, StackServices stack)
{
    public async Task<PlatformMapView> ReadAsync(CancellationToken cancellationToken)
    {
        QueuesView queues = await broker.QueuesAsync(cancellationToken);
        BindingsView bindings = await broker.BindingsAsync(cancellationToken);
        List<string> disagreements = [];
        string? error = queues.Reachable ? (bindings.Reachable ? null : bindings.Error) : queues.Error;

        MapService[] services =
        [
            .. stack.All.Select(service => new MapService(
                service.Name,
                service.Url?.Invoke(options.Value),
                [.. stack.Routes
                    .Where(r => ReachedBy(r.Prefix) == service.Name)
                    .Select(r => new MapRoute(r.Method, r.Prefix, r.Policy))],
                [.. stack.QueuesOf(service).SelectMany(q => Twins(q, queues, bindings))])),
        ];

        if (queues.Reachable)
        {
            foreach (PlatformQueue row in stack.Queues.Where(q => queues.Queues.All(b => b.Name != q.Name)))
            {
                string table = row.Service is null ? "the console's queue table" : "the service manifest's queue table";
                disagreements.Add($"{row.Name} is in {table} but the broker does not list it.");
            }

            foreach (BrokerQueue queue in queues.Queues.Where(q => stack.QueueOf(q.Name) is null))
            {
                disagreements.Add($"{queue.Name} is on the broker but in no service's queue table.");
            }
        }

        foreach ((string? method, string prefix, string policy) in stack.Routes)
        {
            if (ReachedBy(prefix) is null)
            {
                disagreements.Add($"{method ?? "ANY"} {prefix} ({policy}) is a gateway route no service record names.");
            }
        }

        return new PlatformMapView(queues.Reachable && bindings.Reachable, error, services, disagreements);

        // The service with the longest gateway prefix the route falls under: a manifest route may sit under a platform
        // prefix for a method the platform row does not take.
        string? ReachedBy(string prefix) => stack.All
            .SelectMany(s => s.GatewayPrefixes, (service, reached) => (service.Name, Prefix: reached))
            .Where(x => x.Prefix == prefix || GatewayRoutes.Matches(x.Prefix, prefix))
            .OrderByDescending(x => x.Prefix.Length)
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    /// <summary>The table's queue, listed whether or not the broker has it, then whichever parked twins the broker lists.</summary>
    private static IEnumerable<MapQueue> Twins(PlatformQueue row, QueuesView queues, BindingsView bindings)
    {
        MapQueue Describe(string name, long? messages, string? parked) => new(
            name,
            row.Consumer,
            messages,
            parked,
            [.. bindings.Bindings
                .Where(x => x.Destination == name && x.DestinationKind == "queue" && x.Source.Length > 0)
                .Select(x => new MapBinding(x.Source, x.RoutingKey))]);

        BrokerQueue? own = queues.Queues.FirstOrDefault(b => b.Name == row.Name);

        yield return Describe(row.Name, own?.Messages, null);

        foreach (BrokerQueue twin in queues.Queues.Where(b => b.Name != row.Name && ParkedQueues.EndpointOf(b.Name) == row.Name))
        {
            yield return Describe(twin.Name, twin.Messages, twin.Parked);
        }
    }
}

public static class PlatformMapEndpoints
{
    public static IEndpointRouteBuilder MapPlatformMap(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/platform/map",
            async (PlatformMapService map, CancellationToken cancellationToken) =>
                TypedResults.Ok(await map.ReadAsync(cancellationToken)));

        return app;
    }
}
