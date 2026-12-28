using System.Globalization;
using Admin.Host.Broker;
using Admin.Host.Config;
using Admin.Host.Telemetry;
using Microsoft.Extensions.Options;

namespace Admin.Host.Trace;

/// <summary>
/// Builds one correlation id's timeline from Loki's lines, Tempo's spans and the broker's projection
/// snapshot (spec §5.9). The backend's outbox row carries the trace it was written under and the
/// dispatcher delivers it as that trace's child, so a request's trace runs on across the broker into
/// every consume, saga step and later handover. The terminal <see cref="TraceEventKind.Queued"/> event
/// is the broker as of now: the depth of each queue the timeline crossed and anything parked beside it.
/// </summary>
public sealed class EventTraceService(
    GrafanaClient grafana,
    BrokerService broker,
    IOptions<AdminOptions> options,
    TimeProvider time,
    StackServices? services = null)
{
    private readonly StackServices stack = services ?? StackServices.Platform;

    /// <summary>A correlation id reused across many requests must not turn one screen into a hundred Tempo fetches.</summary>
    public const int MaxTraces = 10;

    public const int MaxLines = 1000;

    /// <summary>
    /// Measured 2026-09-16 (plan M5): CorrelationId is Loki structured metadata, the line body is the
    /// formatted message, and a <c>| json</c> stage stamps <c>__error__</c> on every record. Owner of
    /// the scope key: blueprint-backend <c>Common.Web.CorrelationIdExtensions</c> (the literal
    /// "CorrelationId"). The caller has already validated the id against
    /// <see cref="Admin.Host.Api.CorrelationId.IsAdoptable"/>, whose alphabet holds no quote, brace,
    /// backslash or pipe — that validation is what makes this interpolation safe.
    /// </summary>
    public static string LogQl(string correlationId) =>
        $$""""
        {service_name=~".+"} | CorrelationId = "{{correlationId}}"
        """";

    public async Task<TraceView> BuildAsync(string correlationId, TimeSpan window, CancellationToken cancellationToken)
    {
        string windowText = TraceWindow.Format(window);
        DateTimeOffset now = time.GetUtcNow();
        string logQl = LogQl(correlationId);

        // One over the cap, so the boundary is detectable: at exactly MaxLines there is no way to tell
        // a timeline that happened to end there from one Loki stopped counting.
        LokiResult loki = await grafana.QueryAsync(logQl, now - window, now, MaxLines + 1, cancellationToken);

        if (!loki.Reachable)
        {
            return new TraceView(correlationId, windowText, false, loki.Error, [], false, null, []);
        }

        // Sorted before the cap is applied: Loki answers stream by stream, not in time order, so
        // taking the head of the flattened list would drop the newest lines from a later stream while
        // keeping older ones — and with them, the trace ids only they carry.
        LokiLine[] newestFirst = [.. loki.Lines.OrderByDescending(line => line.At)];
        bool linesTruncated = newestFirst.Length > MaxLines;
        IReadOnlyList<LokiLine> lines = linesTruncated ? [.. newestFirst.Take(MaxLines)] : newestFirst;

        string[] allTraceIds = lines
            .Where(line => !string.IsNullOrEmpty(line.TraceId))
            .Select(line => line.TraceId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        string[] traceIds = [.. allTraceIds.Take(MaxTraces)];
        bool truncated = allTraceIds.Length > MaxTraces;

        (string? lokiUid, _) = await grafana.UidAsync(u => u.Loki, cancellationToken);
        (string? tempoUid, string? tempoError) = await grafana.UidAsync(u => u.Tempo, cancellationToken);

        // With no Tempo uid every fetch would fail identically — and because an unresolved datasource
        // is deliberately not cached, each would re-resolve /api/datasources first, up to ten times for
        // one screen. The answer is already known here, so it is written out once per trace.
        TempoResult[] traces = tempoUid is null
            ? [.. traceIds.Select(_ => new TempoResult(false, tempoError ?? "Grafana has no Tempo datasource.", []))]
            : await Task.WhenAll(traceIds.Select(id => grafana.TraceAsync(id, cancellationToken)));

        QueuesView queues = await broker.QueuesAsync(cancellationToken);

        string grafanaUrl = options.Value.GrafanaUrl;
        List<TraceEvent> events = [];

        foreach (LokiLine line in lines)
        {
            events.Add(new TraceEvent(
                line.At,
                "loki",
                line.Service,
                IsFailure(line.Level) ? TraceEventKind.Error : TraceEventKind.Log,
                line.Message,
                line.TraceId,
                lokiUid is not null ? ExploreLink.Loki(grafanaUrl, lokiUid, logQl, windowText) : null));
        }

        // A trace that failed to fetch contributes nothing; its Loki lines are already above.
        foreach (TempoSpan span in traces.Where(trace => trace.Reachable).SelectMany(trace => trace.Spans))
        {
            events.Add(new TraceEvent(
                span.At,
                "tempo",
                span.Service,
                SpanRecogniser.Kind(span, stack.Spans),
                SpanRecogniser.Describe(span, stack.Spans),
                span.TraceId,
                tempoUid is not null ? ExploreLink.Tempo(grafanaUrl, tempoUid, span.TraceId, windowText) : null));
        }

        List<TraceEvent> ordered = [.. events.OrderBy(e => e.At).ThenBy(e => e.Kind)];

        // Stamped now, not at `now`: the broker read is a `docker compose exec` that can take tens of
        // seconds, so the snapshot describes the queue as of here, and a timestamp from before the
        // reads would sit earlier than spans the same request returned.
        DateTimeOffset snapshotAt = time.GetUtcNow();

        // Appended after the sort, never sorted into the middle: it is the end of what this id can see.
        bool handedToTheBroker = ordered.Any(e => e.Kind is TraceEventKind.Outbox or TraceEventKind.Publish);
        string[] crossed = Crossed(
            traces.Where(trace => trace.Reachable).SelectMany(trace => trace.Spans),
            stack.Queues);
        bool consumed = traces.Where(trace => trace.Reachable).SelectMany(trace => trace.Spans).Any(SpanRecogniser.IsConsumeSide);
        bool unread = linesTruncated || truncated || traces.Any(trace => !trace.Reachable);
        string summary = QueuedSummary(queues, crossed, handedToTheBroker, consumed, unread);
        ordered.Add(new TraceEvent(
            snapshotAt,
            "broker",
            BrokerService.Service,
            TraceEventKind.Queued,
            summary,
            null,
            null));

        return new TraceView(
            correlationId,
            windowText,
            true,
            null,
            traceIds,
            truncated,
            Warnings(traceIds, traces, linesTruncated, windowText),
            ordered);
    }

    /// <summary>
    /// What to say when some traces did not come back. A 404 is ordinary — Tempo's retention is
    /// shorter than Loki's, so an older trace is simply gone — but an outage or a missing datasource
    /// reaches here identically, and silently dropping both would present a log-only timeline as
    /// though it were complete.
    /// </summary>
    private static string? Warnings(string[] traceIds, TempoResult[] traces, bool linesTruncated, string windowText)
    {
        string[] both = [.. new[] { LineWarning(linesTruncated, windowText), TempoWarning(traceIds, traces) }.OfType<string>()];

        return both.Length == 0 ? null : string.Join(" ", both);
    }

    /// <summary>
    /// Said when Loki had more to give than the cap allows. Without it a noisy or reused correlation
    /// id reads as a complete timeline, and the trace ids past the cap — and so their spans — are gone
    /// with no sign that they existed.
    /// </summary>
    private static string? LineWarning(bool linesTruncated, string windowText) =>
        linesTruncated
            ? $"More than {MaxLines} log lines carry this correlation id in the last {windowText}; "
                + $"only the newest {MaxLines} are shown, and traces mentioned only in the rest are missing."
            : null;

    private static string? TempoWarning(string[] traceIds, TempoResult[] traces)
    {
        string[] reasons = [.. traces.Where(t => !t.Reachable).Select(t => t.Error ?? "no reason given").Distinct(StringComparer.Ordinal)];

        if (reasons.Length == 0)
        {
            return null;
        }

        int failed = traces.Count(t => !t.Reachable);

        return $"{failed} of {traceIds.Length} trace{(traceIds.Length == 1 ? "" : "s")} could not be read from Tempo, "
            + $"so spans for {(failed == 1 ? "it" : "them")} are missing: {string.Join("; ", reasons)}";
    }

    /// <summary>Owner of the level spellings: the OTLP <c>severity_text</c> Loki carries as a label (plan M5).</summary>
    private static bool IsFailure(string? level) =>
        level is not null && (level.Equals("Error", StringComparison.OrdinalIgnoreCase)
            || level.Equals("Critical", StringComparison.OrdinalIgnoreCase)
            || level.Equals("Fatal", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The queues the timeline's spans name, in <see cref="StackServices.Queues"/>' order. A span's destination may be
    /// an exchange, and only a name the table holds is a queue this console knows. The projection queue is left out
    /// even when a span named it, because the snapshot always shows it first.
    /// </summary>
    internal static string[] Crossed(IEnumerable<TempoSpan> spans, IEnumerable<PlatformQueue> table)
    {
        HashSet<string> named = [.. spans.Select(SpanRecogniser.Queue).OfType<string>()];

        return [.. table.Select(q => q.Name).Where(q => q != PlatformQueues.Projection && named.Contains(q))];
    }

    /// <summary>
    /// The terminal marker's words: the projection queue and every other queue the spans crossed, each with its depth
    /// and anything parked in its <c>_error</c> or <c>_skipped</c> twin, then a sentence where the timeline alone would
    /// mislead: no handover, one that cannot be judged (<paramref name="unread"/>), or one no consume has followed yet.
    /// </summary>
    private static string QueuedSummary(
        QueuesView queues,
        string[] crossed,
        bool handedToTheBroker,
        bool consumed,
        bool unread)
    {
        ProjectionDrain projection = queues.Projection;

        string depth = !queues.Reachable ? $"broker not reachable ({queues.Error})"
            : !projection.Found ? "queue not declared"
            : projection.Messages is not { } messages ? "depth unknown"
            : projection.Drained ? "0 messages (drained)"
            : Waiting(messages);

        // Each queue a span named, read from the same listing: a reachable broker answers for all of them, and an
        // unreachable one has already said so on the projection's line.
        string others = queues.Reachable
            ? string.Concat(crossed.Select(name => $"; {name}: {CrossedDepth(queues, name)}{Parked(queues, name)}"))
            : "";

        // A read-only request, or one whose lines have aged out, never wrote an outbox row, and telling its operator
        // about "the publish" would invent an event this console has no evidence for. A handover with no consume yet
        // is a delivery the dispatcher has not made or a consumer that is not running; the depths say which.
        // Once a consume is on the timeline the rows speak for themselves: the trace carried on across the broker.
        string? why = !handedToTheBroker && unread
            ? " Part of this timeline was not read, so whether anything here was handed to the broker cannot be said."
            : !handedToTheBroker
            ? " No outbox write appears in this timeline, so nothing here was handed to the broker."
            : !consumed
                ? " No consume of the handover appears yet; the depths before this say whether a message is still waiting."
                : null;

        return $"{projection.Queue}: {depth}{Parked(queues, projection.Queue)}{others}.{why}";
    }

    private static string CrossedDepth(QueuesView queues, string name) =>
        queues.Queues.FirstOrDefault(q => q.Name == name) is not { } queue ? "queue not declared"
        : queue.Messages is not { } messages ? "depth unknown"
        : messages == 0 ? "0 messages"
        : Waiting(messages);

    private static string Waiting(long messages) => $"{messages} message{(messages == 1 ? "" : "s")} waiting";

    /// <summary>
    /// A drained queue whose parked twins hold messages is not a step that succeeded, and spec §5.9 step 3 promises
    /// a message parked in an _error or _skipped queue (<see cref="ParkedQueues"/>) shows here rather than as silence.
    /// </summary>
    private static string Parked(QueuesView queues, string name) =>
        string.Concat(ParkedQueues.All
            .Select(kind => queues.Queues.FirstOrDefault(q => q.Name == name + kind.Suffix))
            .OfType<BrokerQueue>()
            .Where(queue => queue.Messages > 0)
            .Select(queue => $", {queue.Messages} parked in {queue.Name}"));
}
