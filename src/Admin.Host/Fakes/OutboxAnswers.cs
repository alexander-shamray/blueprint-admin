namespace Admin.Host.Fakes;

/// <summary>
/// What FakeGrafana answers each <see cref="Telemetry.OutboxSignals"/> query with, keyed by the field that holds the query,
/// as <c>grafana-prometheus-golden-signals.json</c> is keyed by <see cref="Telemetry.GoldenSignals"/>'s. Written by hand in
/// the shape <c>/api/v1/query</c> answers in, not recorded: no live outbox recording has been made. Inventory.Api holds an
/// abandoned Broker row that keeps its lane's age up, Ordering.Api a short Local backlog, Payments.Api a delivery lag that
/// is not a number, and Loyalty.Api stands for a service an adopter added, which no table of the console lists.
/// </summary>
internal static class OutboxAnswers
{
    public const string ByField =
        """
        {
        "PendingCount": {"status":"success","data":{"resultType":"vector","result":[{"metric":{"service_name":"Catalog.Api","lane":"Broker"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Catalog.Api","lane":"Local"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api","lane":"Broker"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api","lane":"Local"},"value":[1791051634.408,"2"]},{"metric":{"service_name":"Inventory.Api","lane":"Broker"},"value":[1791051634.408,"3"]},{"metric":{"service_name":"Inventory.Api","lane":"Local"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Loyalty.Api","lane":"Broker"},"value":[1791051634.408,"1"]},{"metric":{"service_name":"Loyalty.Api","lane":"Local"},"value":[1791051634.408,"0"]}]}},
        "AbandonedCount": {"status":"success","data":{"resultType":"vector","result":[{"metric":{"service_name":"Catalog.Api","lane":"Broker"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Catalog.Api","lane":"Local"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api","lane":"Broker"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api","lane":"Local"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Inventory.Api","lane":"Broker"},"value":[1791051634.408,"1"]},{"metric":{"service_name":"Inventory.Api","lane":"Local"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Loyalty.Api","lane":"Broker"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Loyalty.Api","lane":"Local"},"value":[1791051634.408,"0"]}]}},
        "BrokerOldestAge": {"status":"success","data":{"resultType":"vector","result":[{"metric":{"service_name":"Catalog.Api"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Inventory.Api"},"value":[1791051634.408,"1820"]},{"metric":{"service_name":"Loyalty.Api"},"value":[1791051634.408,"4.2"]}]}},
        "LocalOldestAge": {"status":"success","data":{"resultType":"vector","result":[{"metric":{"service_name":"Catalog.Api"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Ordering.Api"},"value":[1791051634.408,"1.4"]},{"metric":{"service_name":"Inventory.Api"},"value":[1791051634.408,"0"]},{"metric":{"service_name":"Loyalty.Api"},"value":[1791051634.408,"0"]}]}},
        "DeliveryLagP95": {"status":"success","data":{"resultType":"vector","result":[{"metric":{"service_name":"Inventory.Api"},"value":[1791051634.408,"0.09"]},{"metric":{"service_name":"Ordering.Api"},"value":[1791051634.408,"0.12"]},{"metric":{"service_name":"Notifications.Worker"},"value":[1791051634.408,"0.45"]},{"metric":{"service_name":"Payments.Api"},"value":[1791051634.408,"NaN"]},{"metric":{"service_name":"Loyalty.Api"},"value":[1791051634.408,"0.31"]}]}}
        }
        """;
}
