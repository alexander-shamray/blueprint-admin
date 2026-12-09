using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Telemetry;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Admin.Host.Tests.Telemetry;

public sealed class OutboxSignalsTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Datasources = """[{"uid":"loki","type":"loki"},{"uid":"tempo","type":"tempo"},{"uid":"prometheus","type":"prometheus"}]""";

    private static HttpResponseMessage FakeJson(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static string Vector(params string[] series) =>
        $$$"""{"status":"success","data":{"resultType":"vector","result":[{{{string.Join(',', series)}}}]}}""";

    private static string Series(string service, string value) =>
        $$$"""{"metric":{"service_name":"{{{service}}}"},"value":[1789532580,"{{{value}}}"]}""";

    private static string Series(string service, string lane, string value) =>
        $$$"""{"metric":{"service_name":"{{{service}}}","lane":"{{{lane}}}"},"value":[1789532580,"{{{value}}}"]}""";

    private static OutboxSignalsService Service(Func<string, HttpResponseMessage> prometheus) =>
        new(new GrafanaClient(
            new HttpClient(new ScriptedHandler(request => request.RequestUri!.AbsolutePath == "/api/datasources"
                ? FakeJson(Datasources)
                : prometheus(Uri.UnescapeDataString(request.RequestUri!.Query["?query=".Length..])))),
            Options.Create(new AdminOptions())));

    /// <summary>Each query named answers its vector; any other answers an empty one, as Prometheus does for no series.</summary>
    private static Func<string, HttpResponseMessage> Answering(Dictionary<string, string> vectors) =>
        promQl => FakeJson(vectors.GetValueOrDefault(promQl) ?? Vector());

    [Fact]
    public async Task Each_lane_takes_its_age_panel_and_its_own_depth_series()
    {
        OutboxSignalsService outbox = Service(Answering(new()
        {
            [OutboxSignals.PendingCount] = Vector(Series("Ordering.Api", "Broker", "3"), Series("Ordering.Api", "Local", "2")),
            [OutboxSignals.AbandonedCount] = Vector(Series("Ordering.Api", "Broker", "1"), Series("Ordering.Api", "Local", "0")),
            [OutboxSignals.BrokerOldestAge] = Vector(Series("Ordering.Api", "120")),
            [OutboxSignals.LocalOldestAge] = Vector(Series("Ordering.Api", "1.5")),
            [OutboxSignals.DeliveryLagP95] = Vector(Series("Ordering.Api", "0.2")),
        }));

        OutboxView view = await outbox.ReadAsync(Token);

        view.Reachable.ShouldBeTrue();
        ServiceOutbox ordering = view.Services.ShouldHaveSingleItem();
        ordering.Service.ShouldBe("Ordering.Api");
        ordering.DeliveryLagP95Seconds.ShouldBe(0.2);
        ordering.Lanes.ShouldBe([new OutboxLaneSignals("Broker", 120, 3, 1), new OutboxLaneSignals("Local", 1.5, 2, 0)]);
    }

    [Fact]
    public async Task A_service_no_table_of_the_console_lists_is_shown_by_its_service_name()
    {
        OutboxSignalsService outbox = Service(Answering(new()
        {
            [OutboxSignals.PendingCount] = Vector(Series("Loyalty.Api", "Broker", "4")),
            [OutboxSignals.BrokerOldestAge] = Vector(Series("Loyalty.Api", "9")),
        }));

        OutboxView view = await outbox.ReadAsync(Token);

        ServiceOutbox loyalty = view.Services.ShouldHaveSingleItem();
        loyalty.Service.ShouldBe("Loyalty.Api");
        loyalty.Lanes.ShouldBe([new OutboxLaneSignals("Broker", 9, 4, null)]);
        loyalty.DeliveryLagP95Seconds.ShouldBeNull();
    }

    [Fact]
    public async Task A_service_that_only_consumes_has_its_delivery_lag_and_no_lanes()
    {
        OutboxSignalsService outbox = Service(Answering(new()
        {
            [OutboxSignals.DeliveryLagP95] = Vector(Series("Notifications.Worker", "0.45"), Series("Payments.Api", "NaN")),
        }));

        OutboxView view = await outbox.ReadAsync(Token);

        view.Services.Select(s => (s.Service, s.Lanes.Count, s.DeliveryLagP95Seconds))
            .ShouldBe([("Notifications.Worker", 0, 0.45), ("Payments.Api", 0, (double?)null)]);
    }

    [Theory]
    [InlineData(OutboxSignals.PendingCount)]
    [InlineData(OutboxSignals.DeliveryLagP95)]
    public async Task One_query_that_fails_makes_the_strip_unreachable_rather_than_partial(string failing)
    {
        OutboxSignalsService outbox = Service(promQl => promQl == failing
            ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("upstream down") }
            : FakeJson(Vector(Series("Catalog.Api", "Broker", "1"))));

        OutboxView view = await outbox.ReadAsync(Token);

        view.Reachable.ShouldBeFalse();
        view.Error.ShouldNotBeNull().ShouldContain("502");
        view.Services.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_endpoint_answers_the_fake_outbox_in_FakePlatform_mode()
    {
        HttpClient client = factory.CreateClient();

        JsonElement view = await client.GetFromJsonAsync<JsonElement>("/api/telemetry/outbox", Token);

        view.GetProperty("reachable").GetBoolean().ShouldBeTrue();
        Dictionary<string, JsonElement> services = view.GetProperty("services").EnumerateArray()
            .ToDictionary(s => s.GetProperty("service").GetString()!);
        services.Keys.ShouldBe(
            ["Catalog.Api", "Inventory.Api", "Loyalty.Api", "Notifications.Worker", "Ordering.Api", "Payments.Api"],
            ignoreOrder: false);

        // Each query reaches its own answer: a fall-through to the empty vector would null these.
        JsonElement inventoryBroker = services["Inventory.Api"].GetProperty("lanes")[0];
        inventoryBroker.GetProperty("lane").GetString().ShouldBe("Broker");
        inventoryBroker.GetProperty("oldestAgeSeconds").GetDouble().ShouldBe(1820);
        inventoryBroker.GetProperty("pending").GetDouble().ShouldBe(3);
        inventoryBroker.GetProperty("abandoned").GetDouble().ShouldBe(1);
        services["Ordering.Api"].GetProperty("lanes")[1].GetProperty("oldestAgeSeconds").GetDouble().ShouldBe(1.4);
        services["Loyalty.Api"].GetProperty("deliveryLagP95Seconds").GetDouble().ShouldBe(0.31);
        services["Payments.Api"].GetProperty("deliveryLagP95Seconds").ValueKind.ShouldBe(JsonValueKind.Null);
        services["Notifications.Worker"].GetProperty("lanes").GetArrayLength().ShouldBe(0);
    }
}
