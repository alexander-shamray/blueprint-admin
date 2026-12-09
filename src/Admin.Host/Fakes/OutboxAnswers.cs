using System.Text.Json.Nodes;

namespace Admin.Host.Fakes;

/// <summary>
/// FakeGrafana's answer to each <see cref="Telemetry.OutboxSignals"/> query, keyed by its field, in the shape
/// <c>/api/v1/query</c> answers in. Written by hand: no live outbox has been recorded. Loyalty.Api stands for a
/// service an adopter added, which no table of the console lists.
/// </summary>
internal static class OutboxAnswers
{
    private static readonly string[] Services = ["Catalog.Api", "Ordering.Api", "Inventory.Api", "Loyalty.Api"];

    public static readonly string ByField = new JsonObject
    {
        // Inventory.Api's abandoned Broker row keeps its lane's age up; Ordering.Api has a short Local backlog.
        ["PendingCount"] = PerLane(["0", "0"], ["0", "2"], ["3", "0"], ["1", "0"]),
        ["AbandonedCount"] = PerLane(["0", "0"], ["0", "0"], ["1", "0"], ["0", "0"]),
        ["BrokerOldestAge"] = PerService(Services.Zip<string, string>(["0", "0", "1820", "4.2"])),
        ["LocalOldestAge"] = PerService(Services.Zip<string, string>(["0", "1.4", "0", "0"])),

        // Notifications.Worker and Payments.Api have a lag and no outbox series; Payments' quantile is not a number.
        ["DeliveryLagP95"] = PerService(
        [
            ("Inventory.Api", "0.09"),
            ("Ordering.Api", "0.12"),
            ("Notifications.Worker", "0.45"),
            ("Payments.Api", "NaN"),
            ("Loyalty.Api", "0.31"),
        ]),
    }.ToJsonString();

    /// <summary>A Broker and a Local value for each of <see cref="Services"/>, in order.</summary>
    private static JsonObject PerLane(params string[][] values) => Vector(
        Services.Zip(values).SelectMany(s => new[]
        {
            Series(s.First, s.Second[0], "Broker"),
            Series(s.First, s.Second[1], "Local"),
        }));

    private static JsonObject PerService(IEnumerable<(string Service, string Value)> values) =>
        Vector(values.Select(v => Series(v.Service, v.Value, null)));

    private static JsonObject Series(string service, string value, string? lane)
    {
        JsonObject metric = new() { ["service_name"] = service };

        if (lane is not null)
        {
            metric["lane"] = lane;
        }

        return new JsonObject { ["metric"] = metric, ["value"] = new JsonArray(1791051634.408, value) };
    }

    private static JsonObject Vector(IEnumerable<JsonObject> series) => new()
    {
        ["status"] = "success",
        ["data"] = new JsonObject { ["resultType"] = "vector", ["result"] = new JsonArray([.. series]) },
    };
}
