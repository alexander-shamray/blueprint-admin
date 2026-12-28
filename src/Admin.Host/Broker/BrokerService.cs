using System.Text.Json;
using System.Text.Json.Serialization;
using Admin.Host.Compose;
using Admin.Host.Config;
using Microsoft.Extensions.Options;

namespace Admin.Host.Broker;

/// <summary>
/// The four broker inspections run-locally.md gives, through rabbitmqctl inside the Compose rabbitmq
/// container (spec §5.5): the management UI on 15672 has no login, so the console does not use it.
/// </summary>
public sealed class BrokerService(
    ComposeService compose,
    IOptions<AdminOptions> options,
    StackServices? services = null)
{
    private readonly StackServices stack = services ?? StackServices.Platform;

    /// <summary>The Compose service, owned by blueprint-backend deploy/compose/infrastructure.yml.</summary>
    public const string Service = "rabbitmq";

    /// <summary>run-locally.md: error queues are named <c>&lt;endpoint&gt;_error</c>.</summary>
    public const string ErrorSuffix = "_error";

    public async Task<QueuesView> QueuesAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<QueueRow>? rows, string? error) = await ListAsync<QueueRow>(
            ["list_queues", "name", "messages"],
            cancellationToken);

        if (rows is null)
        {
            return new QueuesView(false, error, [], new ProjectionDrain(PlatformQueues.Projection, false, null, false));
        }

        List<BrokerQueue> queues = [.. rows
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => Describe(r.Name, r.Messages))];

        return new QueuesView(true, null, queues, IsDrained(queues, PlatformQueues.Projection));
    }

    /// <summary>
    /// A parked queue's runbook is the backend's, so a manifest queue's twin links none: the adopter's runbooks have no
    /// address here (adopter manifest design §6).
    /// </summary>
    private BrokerQueue Describe(string name, long? messages)
    {
        ParkedKind? kind = ParkedQueues.KindOf(name);
        PlatformQueue? row = stack.QueueOf(name);

        return new BrokerQueue(
            name,
            messages,
            row?.Consumer,
            kind?.Name,
            kind is null || row?.Service is not null
                ? null
                : $"{options.Value.BackendRunbooksUrl.TrimEnd('/')}/{kind.Runbook}");
    }

    public async Task<ExchangesView> ExchangesAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<BrokerExchange>? rows, string? error) = await ListAsync<BrokerExchange>(
            ["list_exchanges", "name", "type"],
            cancellationToken);

        return rows is null
            ? new ExchangesView(false, error, [])
            : new ExchangesView(true, null, [.. rows.OrderBy(r => r.Name, StringComparer.Ordinal)]);
    }

    /// <summary>The five columns run-locally.md's line names, in its order; the JSON keys are those names.</summary>
    public async Task<BindingsView> BindingsAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<BindingRow>? rows, string? error) = await ListAsync<BindingRow>(
            ["list_bindings", "source_name", "source_kind", "destination_name", "destination_kind", "routing_key"],
            cancellationToken);

        return rows is null
            ? new BindingsView(false, error, [])
            : new BindingsView(
                true,
                null,
                [.. rows
                    .OrderBy(r => r.SourceName, StringComparer.Ordinal)
                    .ThenBy(r => r.DestinationName, StringComparer.Ordinal)
                    .ThenBy(r => r.RoutingKey, StringComparer.Ordinal)
                    .Select(r => new BrokerBinding(
                        r.SourceName,
                        r.SourceKind,
                        r.DestinationName,
                        r.DestinationKind,
                        r.RoutingKey))]);
    }

    public async Task<PermissionsView> PermissionsAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<BrokerPermission>? rows, string? error) = await ListAsync<BrokerPermission>(
            ["list_permissions"],
            cancellationToken);

        return rows is null
            ? new PermissionsView(false, error, [])
            : new PermissionsView(true, null, [.. rows.OrderBy(r => r.User, StringComparer.Ordinal)]);
    }

    public static ProjectionDrain IsDrained(IReadOnlyList<BrokerQueue> queues, string queue)
    {
        BrokerQueue? found = queues.FirstOrDefault(q => q.Name == queue);

        return new ProjectionDrain(queue, found is not null, found?.Messages, found?.Messages == 0);
    }

    private async Task<(IReadOnlyList<T>? Rows, string? Error)> ListAsync<T>(
        string[] command,
        CancellationToken cancellationToken)
    {
        CommandOutput output = await compose.ExecAsync(
            Service,
            ["rabbitmqctl", .. command, "--formatter", "json"],
            cancellationToken);

        if (output.Error is not null)
        {
            return (null, output.Error);
        }

        try
        {
            return (RabbitCtlJson.Parse<T>(output.Stdout), null);
        }
        catch (JsonException ex)
        {
            return (null, $"rabbitmqctl {command[0]} output could not be parsed: {ex.Message}");
        }
    }

    private sealed record QueueRow(string Name, long? Messages);

    private sealed record BindingRow(
        [property: JsonPropertyName("source_name")] string SourceName,
        [property: JsonPropertyName("source_kind")] string SourceKind,
        [property: JsonPropertyName("destination_name")] string DestinationName,
        [property: JsonPropertyName("destination_kind")] string DestinationKind,
        [property: JsonPropertyName("routing_key")] string RoutingKey);
}
