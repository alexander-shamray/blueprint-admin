namespace Admin.Host.Telemetry;

/// <summary>
/// One service's golden signals, a value per per-service query panel of the backend's golden-signals dashboard. Each
/// value is null where it is unknown, and which absences are zeros instead is decided by
/// <see cref="TelemetryHealthService"/>.
/// </summary>
public sealed record ServiceSignals(
    string Service,
    double? RequestRate,
    double? ErrorRatio,
    double? LatencyP99Seconds,
    double? DomainRefusalRate,
    double? UnauthorisedRate,
    double? CommandP95Seconds,
    double? QueryP95Seconds);

/// <summary>How many price holds ended, or went on, one way in the last hour; null where the value is not finite.</summary>
public sealed record PriceHoldCount(string Outcome, double? Count);

/// <summary>The dashboard's held-price panels, which have no series per service. No series is no outcome and no time.</summary>
public sealed record HeldPriceSignals(IReadOnlyList<PriceHoldCount> Outcomes, double? AnswerP95Seconds);

/// <summary>The Stack screen's health strip (spec §5.8). Unreachable is a state, not an exception (spec §9).</summary>
public sealed record TelemetryHealthView(
    bool Reachable,
    string? Error,
    IReadOnlyList<ServiceSignals> Services,
    HeldPriceSignals HeldPrices)
{
    public static TelemetryHealthView Unreachable(string? error) => new(false, error, [], new HeldPriceSignals([], null));
}

/// <summary>
/// Runs the <see cref="GoldenSignals"/> queries and joins them on <c>service_name</c>. The query text is the
/// dashboard's, so the join decides which absent series are zeros, as spec §5.8 lists. One failed query makes the
/// whole strip unreachable, never a partial one whose empty cells would look like "no series".
/// </summary>
public sealed class TelemetryHealthService(GrafanaClient grafana)
{
    public async Task<TelemetryHealthView> ReadAsync(CancellationToken cancellationToken)
    {
        // The first query runs alone: it resolves Prometheus's uid, which GrafanaClient caches once
        // resolved but does not gate while resolving, so the rest, fanned out after it, read the cache
        // rather than each asking /api/datasources. A Grafana with no Prometheus stops here, asked once.
        PrometheusResult first = await grafana.InstantQueryAsync(GoldenSignals.RequestRate, cancellationToken);

        if (!first.Reachable)
        {
            return TelemetryHealthView.Unreachable(first.Error);
        }

        PrometheusResult[] rest = await Task.WhenAll(
            grafana.InstantQueryAsync(GoldenSignals.ErrorRatio, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.LatencyP99, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.DomainRefusalRate, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.UnauthorisedRate, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.CommandP95, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.QueryP95, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.PriceHoldOutcomes, cancellationToken),
            grafana.InstantQueryAsync(GoldenSignals.PriceAnswerP95, cancellationToken));

        PrometheusResult[] results = [first, .. rest];

        if (results.FirstOrDefault(r => !r.Reachable) is { } failed)
        {
            return TelemetryHealthView.Unreachable(failed.Error);
        }

        ServiceSignals[] services =
        [
            .. results
                .SelectMany(r => r.Samples)
                .Select(s => s.Service)
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(service => Join(results, service)),
        ];

        return new TelemetryHealthView(true, null, services, HeldPrices(results[7], results[8]));
    }

    private static HeldPriceSignals HeldPrices(PrometheusResult outcomes, PrometheusResult answerP95) =>
        new(
            [
                .. outcomes.Samples
                    .Where(s => s.Outcome is not null)
                    .OrderBy(s => s.Outcome, StringComparer.Ordinal)
                    .Select(s => new PriceHoldCount(s.Outcome!, s.Value)),
            ],
            answerP95.Samples is [PrometheusSample p95, ..] ? p95.Value : null);

    private static ServiceSignals Join(PrometheusResult[] results, string service)
    {
        double? requestRate = ValueFor(results[0], service);
        bool namedByRequestRate = results[0].Samples.Any(s => s.Service == service);

        return new ServiceSignals(
            service,
            requestRate,
            ErrorRatioFor(results[1], service, requestRate),
            ValueFor(results[2], service),
            StatusRateFor(results[3], service, namedByRequestRate),
            StatusRateFor(results[4], service, namedByRequestRate),
            ValueFor(results[5], service),
            ValueFor(results[6], service));
    }

    /// <summary>
    /// The error share, or zero where the service served requests and the ratio has no series for it. Over
    /// no requests the share is undefined, and stays absent.
    /// </summary>
    private static double? ErrorRatioFor(PrometheusResult errors, string service, double? requestRate)
    {
        // Traffic first: the rows are the union of separate instant queries, not one snapshot, and a
        // share over no traffic, or over traffic the request-rate query did not report, is undefined
        // whatever the ratio query returned.
        if (requestRate is not > 0)
        {
            return null;
        }

        // Presence, not value: ValueFor is null for a present sample that is not finite too, and a NaN
        // share is an unknown one, not a zero.
        if (errors.Samples.FirstOrDefault(s => s.Service == service) is { } sample)
        {
            return sample.Value;
        }

        return 0;
    }

    /// <summary>
    /// A status code's rate, summed over the series the panel splits it into, or zero where the counter
    /// never recorded that code. Only for a service the request-rate query names: a refusal rate for a
    /// service with no reported traffic is a cell the strip cannot vouch for.
    /// </summary>
    private static double? StatusRateFor(PrometheusResult result, string service, bool namedByRequestRate)
    {
        if (!namedByRequestRate)
        {
            return null;
        }

        PrometheusSample[] series = [.. result.Samples.Where(s => s.Service == service)];

        return series.Any(s => s.Value is null) ? null : series.Sum(s => s.Value);
    }

    private static double? ValueFor(PrometheusResult result, string service) =>
        result.Samples.FirstOrDefault(s => s.Service == service)?.Value;
}
