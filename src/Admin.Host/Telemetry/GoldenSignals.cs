namespace Admin.Host.Telemetry;

/// <summary>
/// The PromQL of every query panel in blueprint-backend's <c>deploy/observability/dashboards/golden-signals.json</c>
/// (spec §5.8), with <c>$service</c> at "All". A changed panel there is a change here; the range window and the targets
/// in its titles are the dashboard's own.
/// </summary>
public static class GoldenSignals
{
    /// <summary>The matcher that leaves the health probes out of the first three panels.</summary>
    private const string NoProbes = "http_route!~\"/health/live|/health/ready|/health/startup\"";

    /// <summary>The "Request rate" panel, in requests per second, the health probes left out.</summary>
    public const string RequestRate =
        """sum by (service_name) (rate(http_server_request_duration_seconds_count{service_name=~".+", """ + NoProbes +
        """}[5m]))""";

    /// <summary>The "Error ratio" panel: 5xx and server-fault gRPC answers, a fraction of the request rate.</summary>
    public const string ErrorRatio =
        """sum by (service_name) (rate(http_server_request_duration_seconds_count{service_name=~".+", """ + NoProbes +
        """, http_response_status_code=~"5.."}[5m]) or """ +
        """rate(http_server_request_duration_seconds_count{service_name=~".+", """ + NoProbes +
        """, rpc_grpc_status_code=~"2|4|12|13|14|15"}[5m])) / """ +
        """sum by (service_name) (rate(http_server_request_duration_seconds_count{service_name=~".+", """ + NoProbes +
        """}[5m]))""";

    /// <summary>The "Latency p99" panel, in seconds, the health probes and streamed responses left out.</summary>
    public const string LatencyP99 =
        """histogram_quantile(0.99, sum by (service_name, le) (""" +
        """rate(http_server_request_duration_seconds_bucket{service_name=~".+", """ + NoProbes +
        """, http_response_streamed!="true"}[10m])))""";

    /// <summary>The "422 — refused by the domain" panel, in requests per second, split by route.</summary>
    public const string DomainRefusalRate =
        """sum by (service_name, http_route) (rate(http_server_request_duration_seconds_count{service_name=~".+", http_response_status_code="422"}[5m]))""";

    /// <summary>The "401 — rejected before the domain" panel, in requests per second.</summary>
    public const string UnauthorisedRate =
        """sum by (service_name) (rate(http_server_request_duration_seconds_count{service_name=~".+", http_response_status_code="401"}[5m]))""";

    /// <summary>The §13.7 "Command p95" panel, in seconds, over the backend's <c>request.duration</c>.</summary>
    public const string CommandP95 =
        """histogram_quantile(0.95, sum by (service_name, le) (rate(request_duration_seconds_bucket{service_name=~".+", request=~".+Command"}[5m])))""";

    /// <summary>The §13.7 "Query p95" panel, in seconds, over the backend's <c>request.duration</c>.</summary>
    public const string QueryP95 =
        """histogram_quantile(0.95, sum by (service_name, le) (rate(request_duration_seconds_bucket{service_name=~".+", request=~".+Query"}[5m])))""";

    /// <summary>The "Price holds by how they ended" panel, a count over an hour per outcome, with no series per service.</summary>
    public const string PriceHoldOutcomes =
        """sum by (outcome) (increase(orders_price_holds_total{service_name=~".+"}[1h]))""";

    /// <summary>The "Time to answer a new price, p95" panel, in seconds, over an hour and with no series per service.</summary>
    public const string PriceAnswerP95 =
        """histogram_quantile(0.95, sum by (le) (rate(orders_price_answer_duration_seconds_bucket{service_name=~".+"}[1h])))""";
}
