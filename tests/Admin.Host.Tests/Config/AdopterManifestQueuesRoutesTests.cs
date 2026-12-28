using System.Text.Json.Nodes;
using Admin.Host.Api;
using Admin.Host.Broker;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Admin.Host.Platform;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A manifest's queues and routes (adopter manifest design §4.2, §4.3): their load checks, the merged tables, and the
/// broker screen, platform map and policy reads that take them (§6).
/// </summary>
public sealed class AdopterManifestQueuesRoutesTests : IAsyncDisposable
{
    private const string Path = "C:/adopter/console-manifest.json";

    private static readonly RepoPaths Paths =
        new("/repo/backend", "/repo/frontend", "/repo/backend/deploy/compose/docker-compose.yml");

    private static readonly string Exec = $"compose -f {Paths.ComposeFile} exec -T rabbitmq rabbitmqctl ";

    private readonly FakeTimeProvider time = new();

    private readonly FakeProcessRunner runner;

    public AdopterManifestQueuesRoutesTests()
    {
        runner = new FakeProcessRunner(new JobRegistry(time));
    }

    public ValueTask DisposeAsync() => runner.DisposeAsync();

    /// <summary>The loyalty API fronted at <c>/api/v1/loyalty/</c>, and one queue its points worker consumes.</summary>
    internal static JsonObject Loyalty()
    {
        JsonObject manifest = AdopterManifestTests.Loyalty();
        manifest["services"]![0]!["gatewayPrefix"] = "/api/v1/loyalty/";
        manifest["queues"] = new JsonArray(new JsonObject
        {
            ["name"] = "loyalty-order-events",
            ["consumer"] = "Loyalty's points on paid orders",
            ["service"] = "points",
            ["owner"] = "acme/shop-stack Loyalty.Infrastructure.Messaging.EventsQueue",
        });
        manifest["routes"] = new JsonArray(new JsonObject
        {
            ["method"] = null,
            ["prefix"] = "/api/v1/loyalty/",
            ["policy"] = "loyalty:member",
            ["owner"] = "acme/shop-stack gateway appsettings.json, ReverseProxy:Routes",
        });

        return manifest;
    }

    private static ManifestLoad Read(JsonObject manifest) =>
        AdopterManifest.Read(Path, manifest.ToJsonString(), new AdminOptions());

    private static JsonObject Queue(JsonObject manifest) => manifest["queues"]![0]!.AsObject();

    private static JsonObject Route(JsonObject manifest) => manifest["routes"]![0]!.AsObject();

    private static void ShouldRefuse(JsonObject manifest, string reason)
    {
        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Queues.ShouldBeEmpty();
        load.Routes.ShouldBeEmpty();
        load.Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Errors));

        StackServices stack = new(load);
        stack.Queues.ShouldBe(PlatformQueues.Table);
        stack.Routes.ShouldBe(GatewayRoutes.Routes);
    }

    [Fact]
    public void A_loaded_manifest_puts_the_platforms_queues_and_routes_first_and_its_own_after()
    {
        ManifestLoad load = Read(Loyalty());
        StackServices stack = new(load);

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        stack.Queues.Take(PlatformQueues.Table.Length).ShouldBe(PlatformQueues.Table);
        stack.Queues[^1].ShouldBe(new PlatformQueue(
            "loyalty-order-events",
            "Loyalty's points on paid orders",
            "acme/shop-stack Loyalty.Infrastructure.Messaging.EventsQueue",
            "points"));
        stack.Routes.Take(GatewayRoutes.Routes.Length).ShouldBe(GatewayRoutes.Routes);
        stack.Routes[^1].ShouldBe(((string?)null, "/api/v1/loyalty/", "loyalty:member"));
        ManifestView.Of(stack, new AdminOptions()).Counts.ShouldBe(new ManifestCounts(2, 1, 1, 0, 0, 0));
    }

    [Fact]
    public void An_absent_manifest_leaves_each_merged_table_equal_to_its_compiled_in_array()
    {
        StackServices.Platform.Queues.ShouldBe(PlatformQueues.Table);
        StackServices.Platform.Routes.ShouldBe(GatewayRoutes.Routes);
    }

    [Fact]
    public void Every_platform_path_keeps_its_policy_and_a_manifest_path_takes_the_manifests()
    {
        StackServices stack = new(Read(Loyalty()));
        string[] methods = ["GET", "PUT", "POST", "DELETE", "PATCH"];

        foreach ((_, string prefix, _) in GatewayRoutes.Routes)
        {
            foreach (string method in methods)
            {
                stack.PolicyFor(method, prefix)
                    .ShouldBe(StackServices.Platform.PolicyFor(method, prefix), $"{method} {prefix}");
            }
        }

        stack.PolicyFor("POST", "/api/v1/loyalty/points").ShouldBe("loyalty:member");
        StackServices.Platform.PolicyFor("POST", "/api/v1/loyalty/points").ShouldBe(GatewayRoutes.NoRoute);
    }

    [Fact]
    public void A_queue_and_its_parked_twins_resolve_to_the_manifest_row()
    {
        StackServices stack = new(Read(Loyalty()));

        stack.QueueOf("loyalty-order-events_error")!.Consumer.ShouldBe("Loyalty's points on paid orders");
        stack.QueueOf("loyalty-order-events_skipped")!.Service.ShouldBe("points");
        StackServices.Platform.QueueOf("loyalty-order-events").ShouldBeNull();
        stack.QueuesOf(stack.All.Single(s => s.Name == "points")).Select(q => q.Name)
            .ShouldBe(["loyalty-order-events"]);
        stack.QueuesOf(stack.All.Single(s => s.Name == "loyalty")).ShouldBeEmpty();
        stack.QueuesOf(PlatformServices.All.Single(s => s.Name == "ordering")).ShouldNotContain(q => q.Service != null);
    }

    [Fact]
    public void Queue_and_route_shape_is_checked()
    {
        JsonObject name = Loyalty();
        Queue(name)["name"] = "loyalty events";
        ShouldRefuse(name, "is not letters, digits");

        JsonObject parked = Loyalty();
        Queue(parked)["name"] = "loyalty-order-events_error";
        ShouldRefuse(parked, "is a parked queue (error); name its endpoint");

        JsonObject consumer = Loyalty();
        Queue(consumer).Remove("consumer");
        ShouldRefuse(consumer, "queues[0] has no consumer");

        JsonObject unknown = Loyalty();
        Route(unknown)["host"] = "example.com";
        ShouldRefuse(unknown, "routes[0] has the unknown key 'host'");

        JsonObject method = Loyalty();
        Route(method)["method"] = "get";
        ShouldRefuse(method, "routes[0].method 'get' is not null or one of");

        JsonObject prefix = Loyalty();
        Route(prefix)["prefix"] = "api/v1/loyalty/";
        ShouldRefuse(prefix, "does not start with '/'");

        JsonObject table = Loyalty();
        table["routes"] = new JsonObject();
        ShouldRefuse(table, "routes is not an array");

        JsonObject many = Loyalty();
        JsonArray rows = [];
        for (int i = 0; i <= AdopterManifest.MaxQueues; i++)
        {
            rows.Add(new JsonObject
            {
                ["name"] = $"q{i}",
                ["consumer"] = "c",
                ["service"] = "points",
                ["owner"] = "o",
            });
        }

        many["queues"] = rows;
        ShouldRefuse(many, $"queues has {AdopterManifest.MaxQueues + 1} rows");
    }

    [Theory]
    [InlineData("bff-order-events")]
    [InlineData("ordering-commands")]
    public void A_queue_the_platform_names_is_a_clash(string queue)
    {
        JsonObject manifest = Loyalty();
        Queue(manifest)["name"] = queue;

        ShouldRefuse(manifest, $"Queue '{queue}' is already the host's");
    }

    [Fact]
    public void A_queue_another_row_has_is_a_clash()
    {
        JsonObject manifest = Loyalty();
        manifest["queues"]!.AsArray().Add(Queue(manifest).DeepClone());

        ShouldRefuse(manifest, "Queue 'loyalty-order-events' is named twice");
    }

    [Theory]
    [InlineData(null, "/api/v1/")] // the prefix of every platform row under it
    [InlineData("GET", "/api/v1/catalog/loyalty/")] // under the platform's GET catch-all
    [InlineData(null, "/bff/v1/loyalty")] // an exact row under the BFF's catch-all, for any method
    [InlineData("POST", "/api/v1/payments/{id}/refunds")] // the platform's exact row, by another parameter name
    [InlineData("GET", "/API/V1/ORDERS/")] // the gateway matches without regard to case
    public void A_route_overlapping_a_platform_row_for_a_method_both_take_is_a_clash(string? method, string prefix)
    {
        JsonObject manifest = Loyalty();
        manifest["routes"]!.AsArray().Add(new JsonObject
        {
            ["method"] = method,
            ["prefix"] = prefix,
            ["policy"] = "anonymous",
            ["owner"] = "o",
        });

        ShouldRefuse(manifest, "already the host's; a manifest adds routes");
    }

    [Fact]
    public void A_route_under_a_platform_prefix_for_a_method_it_does_not_take_is_no_clash()
    {
        JsonObject manifest = Loyalty();
        Route(manifest)["method"] = "DELETE";
        Route(manifest)["prefix"] = "/api/v1/catalog/loyalty/";
        manifest["services"]![0]!["gatewayPrefix"] = "/api/v1/catalog/loyalty/";

        Read(manifest).State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, Read(manifest).Errors));
    }

    [Fact]
    public void Two_manifest_routes_that_overlap_are_a_clash()
    {
        JsonObject manifest = Loyalty();
        manifest["routes"]!.AsArray().Add(new JsonObject
        {
            ["method"] = "GET",
            ["prefix"] = "/api/v1/loyalty/points/",
            ["policy"] = "anonymous",
            ["owner"] = "o",
        });

        ShouldRefuse(manifest, "overlaps ANY /api/v1/loyalty/");
    }

    [Fact]
    public void A_queue_names_a_manifest_service()
    {
        JsonObject manifest = Loyalty();
        Queue(manifest)["service"] = "ordering";

        ShouldRefuse(manifest, "names the service 'ordering', which is no service of this manifest");
    }

    [Fact]
    public async Task The_broker_names_a_manifest_queues_consumer_and_links_no_backend_runbook_for_its_parked_twin()
    {
        runner.On(
            "docker",
            Exec + "list_queues",
            0,
            "[",
            """{"name":"loyalty-order-events","messages":0}""",
            """,{"name":"loyalty-order-events_error","messages":2}""",
            """,{"name":"ordering-commands_error","messages":1}""",
            "]");
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        StackServices stack = new(Read(Loyalty()));
        BrokerService broker = new(new ComposeService(runner, Paths, time), options, stack);

        QueuesView view = await broker.QueuesAsync(TestContext.Current.CancellationToken);

        BrokerQueue own = view.Queues.Single(q => q.Name == "loyalty-order-events");
        own.Consumer.ShouldBe("Loyalty's points on paid orders");
        BrokerQueue twin = view.Queues.Single(q => q.Name == "loyalty-order-events_error");
        twin.Consumer.ShouldBe("Loyalty's points on paid orders");
        twin.Parked.ShouldBe("error");
        twin.Runbook.ShouldBeNull();
        view.Queues.Single(q => q.Name == "ordering-commands_error").Runbook.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_map_places_a_manifest_route_and_queue_and_says_where_the_broker_and_the_manifest_differ()
    {
        runner.On(
            "docker",
            Exec + "list_queues",
            0,
            "[",
            """{"name":"loyalty-order-events_skipped","messages":3}""",
            "]");
        runner.On("docker", Exec + "list_bindings", 0, "[", "]");
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        StackServices stack = new(Read(Loyalty()));
        BrokerService broker = new(new ComposeService(runner, Paths, time), options, stack);
        PlatformMapService map = new(broker, options, stack);

        PlatformMapView view = await map.ReadAsync(TestContext.Current.CancellationToken);

        view.Services.Single(s => s.Name == "loyalty").Routes
            .ShouldBe([new MapRoute(null, "/api/v1/loyalty/", "loyalty:member")]);
        (string, long?, string?)[] queues =
            [("loyalty-order-events", null, null), ("loyalty-order-events_skipped", 3, "skipped")];
        view.Services.Single(s => s.Name == "points").Queues
            .Select(q => (q.Name, q.Messages, q.Parked))
            .ShouldBe(queues);
        view.Disagreements.ShouldContain(
            "loyalty-order-events is in the service manifest's queue table but the broker does not list it.");
        view.Disagreements
            .ShouldNotContain(d => d.StartsWith("loyalty-order-events_skipped", StringComparison.Ordinal));
        view.Disagreements.ShouldNotContain(d => d.Contains("/api/v1/loyalty/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_map_gives_a_route_under_a_platform_prefix_to_the_service_with_the_longer_prefix()
    {
        runner.On("docker", Exec + "list_queues", 0, "[", "]");
        runner.On("docker", Exec + "list_bindings", 0, "[", "]");
        JsonObject manifest = Loyalty();
        Route(manifest)["method"] = "DELETE";
        Route(manifest)["prefix"] = "/api/v1/catalog/loyalty/";
        manifest["services"]![0]!["gatewayPrefix"] = "/api/v1/catalog/loyalty/";
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        StackServices stack = new(Read(manifest));
        BrokerService broker = new(new ComposeService(runner, Paths, time), options, stack);

        PlatformMapView view = await new PlatformMapService(broker, options, stack)
            .ReadAsync(TestContext.Current.CancellationToken);

        view.Services.Single(s => s.Name == "loyalty").Routes
            .ShouldBe([new MapRoute("DELETE", "/api/v1/catalog/loyalty/", "loyalty:member")]);
        view.Services.Single(s => s.Name == "catalog").Routes.ShouldNotContain(r => r.Prefix.Contains("loyalty"));
    }

    [Fact]
    public async Task The_map_does_not_give_a_route_that_only_begins_like_an_exact_one_to_that_ones_service()
    {
        runner.On("docker", Exec + "list_queues", 0, "[", "]");
        runner.On("docker", Exec + "list_bindings", 0, "[", "]");
        JsonObject manifest = Loyalty();
        JsonNode beside = Route(manifest).DeepClone();
        beside["prefix"] = "/api/v1/shared-carts/"; // the platform's exact row is /api/v1/shared-cart
        manifest["routes"]!.AsArray().Add(beside);
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        StackServices stack = new(Read(manifest));
        BrokerService broker = new(new ComposeService(runner, Paths, time), options, stack);

        PlatformMapView view = await new PlatformMapService(broker, options, stack)
            .ReadAsync(TestContext.Current.CancellationToken);

        view.Services.Single(s => s.Name == "ordering").Routes
            .ShouldNotContain(r => r.Prefix == "/api/v1/shared-carts/");
        view.Disagreements.ShouldContain(d => d.Contains("/api/v1/shared-carts/", StringComparison.Ordinal));
    }

    [Fact]
    public void The_fakes_list_an_empty_row_per_manifest_queue()
    {
        IReadOnlyList<string> lines = FakePlatformScripts.QueueLines(Read(Loyalty()).Queues);

        lines[^1].ShouldBe("]");
        lines[^2].ShouldBe(""",{"name":"loyalty-order-events","messages":0}""");
        FakePlatformScripts.QueueLines([]).ShouldBe(FakePlatformScripts.FixtureLines("rabbitmq-queues.json"));
    }
}
