using System.Globalization;
using System.Text.Json;
using Admin.Host.Config;
using Microsoft.Extensions.Options;

namespace Admin.Host.Telemetry;

/// <summary>
/// Reads Loki and Tempo through Grafana's datasource proxy (measured 2026-09-16, plan M7:
/// <c>POST /api/ds/query</c> answers Grafana data frames instead of Loki's and Tempo's own
/// documented shapes, so the proxy path is used everywhere here). Prometheus is read the same way,
/// against its documented <c>/api/v1/query</c> envelope; that path has not been measured through
/// this Grafana. Every failure is turned into a <c>Reachable: false</c> state (spec §9); nothing is
/// thrown to the endpoint.
/// </summary>
public sealed class GrafanaClient(HttpClient http, IOptions<AdminOptions> options)
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    // Cached per datasource, and only once resolved: a Grafana that was down at first use, or one
    // that has not provisioned a datasource yet, must be asked again for what it did not answer —
    // without that absence making every read of the datasources it did answer re-resolve too.
    private string? lokiUid;
    private string? tempoUid;
    private string? prometheusUid;

    public async Task<DatasourceUids> UidsAsync(CancellationToken cancellationToken)
    {
        if (lokiUid is not null && tempoUid is not null && prometheusUid is not null)
        {
            return new DatasourceUids(lokiUid, tempoUid, prometheusUid);
        }

        (DatasourceUids? found, string? error) = await GetAsync(
            "api/datasources",
            (status, _) => $"Grafana answered {status} for its datasource list.",
            ReadUids,
            cancellationToken);

        lokiUid ??= found?.Loki;
        tempoUid ??= found?.Tempo;
        prometheusUid ??= found?.Prometheus;

        return Cached(error);
    }

    private static DatasourceUids ReadUids(JsonElement root)
    {
        string? loki = null;
        string? tempo = null;
        string? prometheus = null;

        foreach (JsonElement entry in root.EnumerateArray())
        {
            string? type = entry.GetProperty("type").GetString();
            string? uid = entry.GetProperty("uid").GetString();

            switch (type)
            {
                case "loki":
                    loki = uid;
                    break;
                case "tempo":
                    tempo = uid;
                    break;
                case "prometheus":
                    prometheus = uid;
                    break;
            }
        }

        return new DatasourceUids(loki, tempo, prometheus);
    }

    private DatasourceUids Cached(string? error) => new(lokiUid, tempoUid, prometheusUid, error);

    /// <summary>
    /// One datasource's uid: the cached one when it has resolved, so a missing sibling costs this
    /// read nothing, otherwise a fresh resolve and the reason it did not answer.
    /// </summary>
    public async Task<(string? Uid, string? Error)> UidAsync(Func<DatasourceUids, string?> pick, CancellationToken cancellationToken)
    {
        if (pick(Cached(null)) is { } cached)
        {
            return (cached, null);
        }

        DatasourceUids resolved = await UidsAsync(cancellationToken);

        return (pick(resolved), resolved.Error);
    }

    /// <summary>
    /// A Loki range query through the datasource proxy. <paramref name="from"/>/<paramref name="to"/>
    /// are converted to nanoseconds (measured 2026-09-16, plan M7): <c>from.ToUnixTimeMilliseconds() * 1_000_000L</c>.
    /// </summary>
    public async Task<LokiResult> QueryAsync(string logQl, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken cancellationToken)
    {
        long start = from.ToUnixTimeMilliseconds() * 1_000_000L;
        long end = to.ToUnixTimeMilliseconds() * 1_000_000L;

        (List<LokiLine>? lines, string? error) = await ProxyAsync(
            "Loki",
            u => u.Loki,
            $"loki/api/v1/query_range?query={Uri.EscapeDataString(logQl)}&start={start}&end={end}&limit={limit}",
            ReadLines,
            cancellationToken);

        return new LokiResult(lines is not null, error, lines ?? []);
    }

    private static List<LokiLine> ReadLines(JsonElement root)
    {
        List<LokiLine> lines = [];

        foreach (JsonElement stream in root.GetProperty("data").GetProperty("result").EnumerateArray())
        {
            JsonElement labels = stream.GetProperty("stream");
            string service = labels.TryGetProperty("service_name", out JsonElement serviceElement) ? serviceElement.GetString() ?? "" : "";
            string? level = labels.TryGetProperty("severity_text", out JsonElement levelElement) ? levelElement.GetString() : null;
            string? traceId = labels.TryGetProperty("trace_id", out JsonElement traceIdElement) ? traceIdElement.GetString() : null;

            foreach (JsonElement value in stream.GetProperty("values").EnumerateArray())
            {
                long ns = long.Parse(value[0].GetString()!, CultureInfo.InvariantCulture);
                string message = value[1].GetString() ?? "";
                lines.Add(new LokiLine(At(ns), service, level, message, traceId));
            }
        }

        return lines;
    }

    /// <summary>
    /// A Tempo trace fetch through the datasource proxy. Ids in the response are base64 (measured
    /// 2026-09-16, plan M6) and are decoded to lowercase hex here; a malformed id is skipped, not fatal.
    /// </summary>
    public async Task<TempoResult> TraceAsync(string traceIdHex, CancellationToken cancellationToken)
    {
        (List<TempoSpan>? spans, string? error) = await ProxyAsync(
            "Tempo",
            u => u.Tempo,
            $"api/traces/{Uri.EscapeDataString(traceIdHex)}",
            ReadSpans,
            cancellationToken);

        return new TempoResult(spans is not null, error, spans ?? []);
    }

    private static List<TempoSpan> ReadSpans(JsonElement root)
    {
        List<TempoSpan> spans = [];

        foreach (JsonElement batch in root.GetProperty("batches").EnumerateArray())
        {
            string service = ServiceNameOf(batch);

            foreach (JsonElement scopeSpan in batch.GetProperty("scopeSpans").EnumerateArray())
            {
                foreach (JsonElement span in scopeSpan.GetProperty("spans").EnumerateArray())
                {
                    TempoSpan? parsed = ParseSpan(span, service);

                    if (parsed is not null)
                    {
                        spans.Add(parsed);
                    }
                }
            }
        }

        return spans;
    }

    /// <summary>
    /// A Prometheus instant query through the datasource proxy, evaluated now. The answer is
    /// Prometheus's own <c>/api/v1/query</c> envelope; each series is read for its
    /// <c>service_name</c> label, which is what every <see cref="GoldenSignals"/> query groups by.
    /// </summary>
    public async Task<PrometheusResult> InstantQueryAsync(string promQl, CancellationToken cancellationToken)
    {
        (List<PrometheusSample>? samples, string? error) = await ProxyAsync(
            "Prometheus",
            u => u.Prometheus,
            $"api/v1/query?query={Uri.EscapeDataString(promQl)}",
            ReadSamples,
            cancellationToken);

        return new PrometheusResult(samples is not null, error, samples ?? []);
    }

    private static List<PrometheusSample> ReadSamples(JsonElement root)
    {
        List<PrometheusSample> samples = [];

        foreach (JsonElement series in root.GetProperty("data").GetProperty("result").EnumerateArray())
        {
            JsonElement metric = series.GetProperty("metric");
            string service = metric.TryGetProperty("service_name", out JsonElement serviceElement) ? serviceElement.GetString() ?? "" : "";
            string? text = series.GetProperty("value")[1].GetString();
            double? value = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed)
                ? parsed
                : null;

            samples.Add(new PrometheusSample(service, value));
        }

        return samples;
    }

    /// <summary>
    /// The alerting rules Prometheus loaded, through the same datasource proxy: its documented
    /// <c>/api/v1/rules?type=alert</c>. These are Prometheus's rules, not Grafana-managed ones, so Grafana's own
    /// alerting API would list none of them (backend#502). A Prometheus that loaded nothing answers an empty list, which
    /// is a reachable state and not the same as one that did not answer.
    /// </summary>
    public async Task<RulesResult> RulesAsync(CancellationToken cancellationToken)
    {
        (List<AlertRule>? rules, string? error) = await ProxyAsync(
            "Prometheus",
            u => u.Prometheus,
            "api/v1/rules?type=alert",
            ReadRules,
            cancellationToken);

        return new RulesResult(rules is not null, error, rules ?? []);
    }

    private static List<AlertRule> ReadRules(JsonElement root)
    {
        List<AlertRule> rules = [];

        foreach (JsonElement group in root.GetProperty("data").GetProperty("groups").EnumerateArray())
        {
            string groupName = group.GetProperty("name").GetString() ?? "";

            foreach (JsonElement rule in group.GetProperty("rules").EnumerateArray())
            {
                if (rule.GetProperty("type").GetString() != "alerting")
                {
                    continue;
                }

                rules.Add(new AlertRule(
                    rule.GetProperty("name").GetString() ?? "",
                    groupName,
                    rule.GetProperty("state").GetString() ?? "",
                    rule.GetProperty("health").GetString() ?? "",
                    StringIn(rule, "labels", "severity"),
                    StringIn(rule, "annotations", "summary"),
                    rule.TryGetProperty("alerts", out JsonElement alerts) ? alerts.GetArrayLength() : 0));
            }
        }

        return rules;
    }

    private static string? StringIn(JsonElement rule, string map, string key) =>
        rule.TryGetProperty(map, out JsonElement values) && values.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;

    /// <summary>One read of a datasource through Grafana's proxy: the answer, or the reason there is none.</summary>
    private async Task<(T? Answer, string? Error)> ProxyAsync<T>(
        string datasource,
        Func<DatasourceUids, string?> pick,
        string path,
        Func<JsonElement, T> read,
        CancellationToken cancellationToken)
        where T : class
    {
        (string? uid, string? error) = await UidAsync(pick, cancellationToken);

        if (uid is null)
        {
            return (null, error ?? $"Grafana has no {datasource} datasource.");
        }

        return await GetAsync(
            $"api/datasources/proxy/uid/{uid}/{path}",
            (status, body) => $"{datasource} answered {status}: {body}",
            read,
            cancellationToken);
    }

    /// <summary>
    /// GETs <paramref name="path"/> under <c>Admin:GrafanaUrl</c>. <paramref name="read"/> runs inside
    /// the catch, so an answer of the wrong shape is an error too, and it must return nothing that
    /// still reads the document, which is disposed here.
    /// </summary>
    private async Task<(T? Answer, string? Error)> GetAsync<T>(
        string path,
        Func<int, string, string> refusal,
        Func<JsonElement, T> read,
        CancellationToken cancellationToken)
        where T : class
    {
        string grafana = options.Value.GrafanaUrl;

        if (!Uri.TryCreate($"{grafana.TrimEnd('/')}/{path}", UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (null, $"Admin:GrafanaUrl '{grafana}' is not an absolute http(s) URL.");
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CallTimeout);

        try
        {
            using HttpResponseMessage response = await http.GetAsync(uri, timeout.Token);
            string body = await response.Content.ReadAsStringAsync(timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                return (null, refusal((int)response.StatusCode, body));
            }

            using JsonDocument document = JsonDocument.Parse(body);

            return (read(document.RootElement), null);
        }
        catch (Exception e) when (IsUnreachable(e, cancellationToken))
        {
            return (null, e.Message);
        }
    }

    /// <summary>
    /// Every failure this client can turn into a <c>Reachable: false</c> state rather than throw to
    /// the endpoint: the network/timeout set <see cref="Admin.Host.Identity.TokenService"/> uses,
    /// widened for a well-formed-JSON-but-wrong-shape 200 (a Grafana version that renames a field, or
    /// an error body on a success status) the way <c>TokenService.GetAsync</c>'s last catch clause does.
    /// <para>
    /// The shape failures are not only missing or mistyped properties: a nanosecond value too large
    /// for <see cref="long"/> or for <see cref="DateTimeOffset"/> throws <see cref="OverflowException"/>
    /// or <see cref="ArgumentOutOfRangeException"/>, and a <c>values</c> entry shorter than
    /// <c>[timestamp, line]</c> throws <see cref="IndexOutOfRangeException"/>. A malformed answer is
    /// an unreachable Grafana (spec §9), never a 500 from this console.
    /// </para>
    /// </summary>
    private static bool IsUnreachable(Exception e, CancellationToken cancellationToken) =>
        (e is HttpRequestException or JsonException or OperationCanceledException or KeyNotFoundException
            or InvalidOperationException or FormatException or ArgumentException or OverflowException
            or IndexOutOfRangeException or IOException)
        && !cancellationToken.IsCancellationRequested;

    /// <summary>
    /// A Unix nanosecond timestamp as a <see cref="DateTimeOffset"/>, keeping the 100-nanosecond tick
    /// precision the type has. Going through milliseconds would collapse distinct events inside one
    /// millisecond to the same instant, and the timeline's tie-break is by kind, not by time — so a
    /// span and the line it scopes could come back in the wrong order.
    /// </summary>
    private static DateTimeOffset At(long unixNanoseconds) => DateTimeOffset.UnixEpoch.AddTicks(unixNanoseconds / 100);

    /// <summary>Converts raw bytes (for example a W3C trace or span id) to lowercase hex.</summary>
    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>Decodes a Tempo base64 id (plan M6) to lowercase hex; null or malformed input yields null rather than throwing.</summary>
    internal static string? FromBase64(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return null;
        }

        try
        {
            return Hex(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static TempoSpan? ParseSpan(JsonElement span, string service)
    {
        string? traceId = FromBase64(span.GetProperty("traceId").GetString());
        string? spanId = FromBase64(span.GetProperty("spanId").GetString());

        if (traceId is null || spanId is null)
        {
            return null;
        }

        string? parentSpanId = span.TryGetProperty("parentSpanId", out JsonElement parentElement)
            ? FromBase64(parentElement.GetString())
            : null;

        long startNs = long.Parse(span.GetProperty("startTimeUnixNano").GetString()!, CultureInfo.InvariantCulture);
        long endNs = long.Parse(span.GetProperty("endTimeUnixNano").GetString()!, CultureInfo.InvariantCulture);

        Dictionary<string, string> attributes = [];

        if (span.TryGetProperty("attributes", out JsonElement attributesElement))
        {
            foreach (JsonElement attribute in attributesElement.EnumerateArray())
            {
                attributes[attribute.GetProperty("key").GetString() ?? ""] = AttributeValue(attribute.GetProperty("value"));
            }
        }

        bool failed = span.TryGetProperty("status", out JsonElement statusElement) &&
            statusElement.TryGetProperty("code", out JsonElement codeElement) &&
            codeElement.GetString() == "STATUS_CODE_ERROR";

        return new TempoSpan(
            traceId,
            spanId,
            parentSpanId,
            service,
            span.GetProperty("name").GetString() ?? "",
            span.GetProperty("kind").GetString() ?? "",
            At(startNs),
            TimeSpan.FromTicks((endNs - startNs) / 100),
            attributes,
            failed);
    }

    private static string ServiceNameOf(JsonElement batch)
    {
        if (batch.TryGetProperty("resource", out JsonElement resource) &&
            resource.TryGetProperty("attributes", out JsonElement attributes))
        {
            foreach (JsonElement attribute in attributes.EnumerateArray())
            {
                if (attribute.GetProperty("key").GetString() == "service.name")
                {
                    return AttributeValue(attribute.GetProperty("value"));
                }
            }
        }

        return "";
    }

    /// <summary>Flattens a Tempo/OTLP attribute value's tagged union (plan M6) to a string.</summary>
    private static string AttributeValue(JsonElement value)
    {
        if (value.TryGetProperty("stringValue", out JsonElement stringValue))
        {
            return stringValue.GetString() ?? "";
        }

        if (value.TryGetProperty("intValue", out JsonElement intValue))
        {
            return intValue.GetString() ?? "";
        }

        if (value.TryGetProperty("boolValue", out JsonElement boolValue))
        {
            return boolValue.GetBoolean() ? "true" : "false";
        }

        if (value.TryGetProperty("doubleValue", out JsonElement doubleValue))
        {
            return doubleValue.GetDouble().ToString(CultureInfo.InvariantCulture);
        }

        return "";
    }
}
