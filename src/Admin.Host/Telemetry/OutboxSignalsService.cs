namespace Admin.Host.Telemetry;

/// <summary>
/// One outbox lane of one service, a value per panel of the backend's outbox dashboard: the age of its oldest
/// unprocessed row in seconds, and its pending and abandoned rows. Each is null where the panel has no series for
/// the lane, because a gauge that did not report is unknown, not empty.
/// </summary>
public sealed record OutboxLaneSignals(string Lane, double? OldestAgeSeconds, double? Pending, double? Abandoned);

/// <summary>
/// One service's outbox lanes, and the p95 of the delivery lag its consumers measured, which belongs to the service
/// and not to a lane: <c>messaging.delivery.lag</c> is recorded where a message is consumed.
/// </summary>
public sealed record ServiceOutbox(string Service, IReadOnlyList<OutboxLaneSignals> Lanes, double? DeliveryLagP95Seconds);

/// <summary>The outbox strip (spec §5.8). Unreachable is a state, not an exception (spec §9).</summary>
public sealed record OutboxView(bool Reachable, string? Error, IReadOnlyList<ServiceOutbox> Services);

/// <summary>
/// Runs the <see cref="OutboxSignals"/> queries and joins them on <c>service_name</c> and <c>lane</c>. A service is
/// every name any query answers, so one the console's own tables do not list shows as the platform's do. The two
/// age panels each hold one lane, which is the lane their rows go under. One failed query makes the whole strip
/// unreachable, as the golden-signal strip does.
/// </summary>
public sealed class OutboxSignalsService(GrafanaClient grafana)
{
    private const string Broker = "Broker";
    private const string Local = "Local";

    public async Task<OutboxView> ReadAsync(CancellationToken cancellationToken)
    {
        // Alone first, as TelemetryHealthService's first query is: it resolves Prometheus's uid for the rest.
        PrometheusResult first = await grafana.InstantQueryAsync(OutboxSignals.PendingCount, cancellationToken);

        if (!first.Reachable)
        {
            return new OutboxView(false, first.Error, []);
        }

        PrometheusResult[] rest = await Task.WhenAll(
            grafana.InstantQueryAsync(OutboxSignals.AbandonedCount, cancellationToken),
            grafana.InstantQueryAsync(OutboxSignals.BrokerOldestAge, cancellationToken),
            grafana.InstantQueryAsync(OutboxSignals.LocalOldestAge, cancellationToken),
            grafana.InstantQueryAsync(OutboxSignals.DeliveryLagP95, cancellationToken));

        if (rest.FirstOrDefault(r => !r.Reachable) is { } failed)
        {
            return new OutboxView(false, failed.Error, []);
        }

        Answers answers = new(first, rest[0], rest[1], rest[2], rest[3]);
        PrometheusResult[] all = [first, .. rest];

        ServiceOutbox[] services =
        [
            .. all
                .SelectMany(r => r.Samples)
                .Select(s => s.Service)
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(service => Join(answers, service)),
        ];

        return new OutboxView(true, null, services);
    }

    private sealed record Answers(
        PrometheusResult Pending,
        PrometheusResult Abandoned,
        PrometheusResult BrokerAge,
        PrometheusResult LocalAge,
        PrometheusResult DeliveryLag);

    private static ServiceOutbox Join(Answers answers, string service)
    {
        List<string> lanes =
        [
            .. answers.Pending.Samples.Concat(answers.Abandoned.Samples)
                .Where(s => s.Service == service && !string.IsNullOrEmpty(s.Lane))
                .Select(s => s.Lane!),
        ];

        if (Has(answers.BrokerAge, service))
        {
            lanes.Add(Broker);
        }

        if (Has(answers.LocalAge, service))
        {
            lanes.Add(Local);
        }

        OutboxLaneSignals[] joined =
        [
            .. lanes
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(lane => new OutboxLaneSignals(
                    lane,
                    AgeFor(answers, service, lane),
                    LaneValue(answers.Pending, service, lane),
                    LaneValue(answers.Abandoned, service, lane))),
        ];

        return new ServiceOutbox(service, joined, Value(answers.DeliveryLag, service));
    }

    private static double? AgeFor(Answers answers, string service, string lane) => lane switch
    {
        Broker => Value(answers.BrokerAge, service),
        Local => Value(answers.LocalAge, service),
        _ => null,
    };

    private static bool Has(PrometheusResult result, string service) => result.Samples.Any(s => s.Service == service);

    private static double? Value(PrometheusResult result, string service) =>
        result.Samples.FirstOrDefault(s => s.Service == service)?.Value;

    private static double? LaneValue(PrometheusResult result, string service, string lane) =>
        result.Samples.FirstOrDefault(s => s.Service == service && s.Lane == lane)?.Value;
}
