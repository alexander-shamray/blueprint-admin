namespace Admin.Host.Telemetry;

/// <summary>
/// The PromQL expressions of the lane-age, depth and delivery panels of blueprint-backend's
/// <c>deploy/observability/dashboards/outbox.json</c> (spec §5.8), copied with the dashboard's <c>$service</c>
/// variable at "All", so they select by <c>service_name</c> and name every service that records the backend's
/// <c>OutboxMetrics</c> and <c>MessagingMetrics</c>, listed by the console or not. A changed panel there is a change
/// here, and the window each query ranges over is the dashboard's.
/// </summary>
public static class OutboxSignals
{
    /// <summary>The "Broker lane — oldest unprocessed" panel, in seconds.</summary>
    public const string BrokerOldestAge =
        $$"""max by (service_name) (outbox_oldest_age_seconds{service_name=~".+", lane="{{OutboxLanes.Broker}}"})""";

    /// <summary>The "Local lane — oldest unprocessed" panel, in seconds.</summary>
    public const string LocalOldestAge =
        $$"""max by (service_name) (outbox_oldest_age_seconds{service_name=~".+", lane="{{OutboxLanes.Local}}"})""";

    /// <summary>The "Pending rows, per lane" panel, a count.</summary>
    public const string PendingCount =
        """max by (service_name, lane) (outbox_pending_count{service_name=~".+"})""";

    /// <summary>The "Abandoned rows, per lane" panel, a count.</summary>
    public const string AbandonedCount =
        """max by (service_name, lane) (outbox_abandoned_count{service_name=~".+"})""";

    /// <summary>The "Event end-to-end p95" panel, in seconds: <c>messaging.delivery.lag</c>, per consuming service.</summary>
    public const string DeliveryLagP95 =
        """histogram_quantile(0.95, sum by (service_name, le) (rate(messaging_delivery_lag_seconds_bucket{service_name=~".+"}[5m])))""";
}

/// <summary>
/// The <c>lane</c> label values the two age panels select, interpolated into <see cref="OutboxSignals"/> so the drift
/// check on those queries holds these too, and the join files each age panel under the lane it selects.
/// </summary>
public static class OutboxLanes
{
    public const string Broker = "Broker";

    public const string Local = "Local";
}
