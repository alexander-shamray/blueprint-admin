using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Tests.Identity;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A manifest's processes (adopter manifest design §4.6): their load checks of §5.1, §5.4 and §5.5, one refusal each,
/// the view the Scenario screen's strip reads them from (§6.1), and the fakes' 404 to each read (§8).
/// </summary>
public sealed class AdopterManifestProcessesTests
{
    private const string Path = "C:/adopter/console-manifest.json";

    private const string Award = "/api/v1/loyalty/orders/{id}/award";

    private const string OrderId = "0199a1b2-0000-7000-8000-0000000000aa";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The loyalty API behind its gateway prefix, with the award process read through the gateway, and the points
    /// worker given a url of its own so a second process is read on it directly.
    /// </summary>
    internal static JsonObject Loyalty()
    {
        JsonObject manifest = AdopterManifestQueuesRoutesTests.Loyalty();
        manifest["services"]![1]!["url"] = "http://localhost:5111";
        manifest["processes"] = new JsonArray(
            new JsonObject
            {
                ["name"] = "points-award",
                ["service"] = "loyalty",
                ["read"] = Award,
                ["key"] = "order",
                ["owner"] = "acme/shop-stack Loyalty.Application.Awards.PointsAwardProcess.Name",
            },
            new JsonObject
            {
                ["name"] = "Points.Expiry",
                ["service"] = "points",
                ["read"] = "/expiries/{id}",
                ["key"] = "order",
                ["owner"] = "acme/shop-stack Points.Application.Expiry.ExpiryProcess.Name",
            });

        return manifest;
    }

    private static ManifestLoad Read(JsonObject manifest) =>
        AdopterManifest.Read(Path, manifest.ToJsonString(), new AdminOptions());

    private static JsonObject Row(JsonObject manifest, int index = 0) => manifest["processes"]![index]!.AsObject();

    private static void ShouldRefuse(JsonObject manifest, string reason)
    {
        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Processes.ShouldBeEmpty();
        load.Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Errors));
        new StackServices(load).Processes.ShouldBeEmpty();
    }

    [Fact]
    public void A_loaded_manifests_processes_are_its_rows_in_file_order_each_read_where_its_services_operations_go()
    {
        ManifestLoad load = Read(Loyalty());
        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        StackServices stack = new(load);
        AdminOptions options = new();

        stack.Processes.Select(p => p.Name).ShouldBe(["points-award", "Points.Expiry"]);
        stack.ProcessUrl(stack.Processes[0], options).ShouldBe(options.GatewayUrl.TrimEnd('/') + Award);
        stack.ProcessUrl(stack.Processes[1], options).ShouldBe("http://localhost:5111/expiries/{id}");

        ManifestView view = ManifestView.Of(stack, options);
        view.Counts.Processes.ShouldBe(2);
        view.Processes.ShouldBe(
        [
            new ManifestProcessView(
                "points-award",
                "loyalty",
                options.GatewayUrl.TrimEnd('/') + Award,
                "order",
                "acme/shop-stack Loyalty.Application.Awards.PointsAwardProcess.Name"),
            new ManifestProcessView(
                "Points.Expiry",
                "points",
                "http://localhost:5111/expiries/{id}",
                "order",
                "acme/shop-stack Points.Application.Expiry.ExpiryProcess.Name"),
        ]);
    }

    [Fact]
    public void The_playwright_fixture_manifest_loads_with_its_processes()
    {
        string root = Drift.Backend.AdminRoot;
        string fixture = System.IO.Path.Combine(root, "src", "Admin.Web", "e2e", "adopter-manifest.json");

        ManifestLoad load = AdopterManifest.Load(new AdminOptions { ServiceManifest = fixture }, root);

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        load.Processes.Select(p => p.Name).ShouldBe(["points-award", "points-refund"]);
    }

    [Fact]
    public void An_absent_manifest_has_no_processes_and_its_view_lists_none()
    {
        StackServices.Platform.Processes.ShouldBeEmpty();
        ManifestView.Of(StackServices.Platform, new AdminOptions()).Processes.ShouldBeEmpty();
    }

    [Fact]
    public void More_processes_than_the_bound_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        JsonArray rows = manifest["processes"]!.AsArray();

        for (int i = rows.Count; i <= AdopterManifest.MaxProcesses; i++)
        {
            JsonObject row = Row(manifest).DeepClone().AsObject();
            row["name"] = $"award-{i}";
            rows.Add(row);
        }

        ShouldRefuse(manifest, $"a manifest holds at most {AdopterManifest.MaxProcesses}");
    }

    [Fact]
    public void An_unknown_key_on_a_process_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["limit"] = "PT5M";

        ShouldRefuse(manifest, "processes[0] has the unknown key 'limit'");
    }

    [Fact]
    public void A_process_with_no_read_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        Row(manifest).Remove("read");

        ShouldRefuse(manifest, "processes[0] has no read");
    }

    [Theory]
    [InlineData("points award")]
    [InlineData("points/award")]
    [InlineData("points:award")]
    public void A_process_name_outside_its_pattern_is_a_refusal(string name)
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["name"] = name;

        ShouldRefuse(manifest, $"processes[0].name '{name}' is not letters, digits");
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("Order")]
    public void A_key_other_than_order_is_a_refusal(string key)
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["key"] = key;

        ShouldRefuse(manifest, $"processes[0].key '{key}' is not 'order'");
    }

    [Theory]
    [InlineData("api/v1/loyalty/orders/{id}/award", "does not start with '/'")]
    [InlineData("/api/v1/loyalty/orders/{id}/award?full=true", "has a query, a fragment or a percent sign")]
    [InlineData("/api/v1/loyalty/orders/{id}/award#top", "has a query, a fragment or a percent sign")]
    [InlineData("/api/v1/loyalty/orders/%7Bid%7D/award", "has a query, a fragment or a percent sign")]
    [InlineData("/api/v1/loyalty/orders/award", "does not have exactly one whole segment {id}")]
    [InlineData("/api/v1/loyalty/orders/{id}/award/{id}", "does not have exactly one whole segment {id}")]
    [InlineData("/api/v1/loyalty/orders/id-{id}/award", "does not have exactly one whole segment {id}")]
    [InlineData("/api/v1/loyalty/../orders/{id}", "has the segment '..'")]
    [InlineData("/api/v1/loyalty/./orders/{id}", "has the segment '.'")]
    [InlineData("/api/v1/loyalty//orders/{id}", "has the segment ''")]
    [InlineData("/api/v1/loyalty/orders/{id}/", "has the segment ''")]
    [InlineData("/api/v1/loyalty/orders/{orderId}/{id}", "has the segment '{orderId}'")]
    public void A_read_the_console_would_not_send_as_named_is_a_refusal(string read, string fault)
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["read"] = read;

        ShouldRefuse(manifest, $"processes[0].read '{read}' {fault}");
    }

    [Fact]
    public void A_process_name_another_row_has_is_a_clash()
    {
        JsonObject manifest = Loyalty();
        Row(manifest, 1)["name"] = "points-award";

        ShouldRefuse(manifest, "Process 'points-award' is named twice");
    }

    [Fact]
    public void A_process_named_as_the_platforms_saga_is_no_clash()
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["name"] = "OrderFulfilment";

        Read(manifest).State.ShouldBe(ManifestState.Loaded);
    }

    [Fact]
    public void A_process_naming_no_manifest_service_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["service"] = "ordering";

        ShouldRefuse(
            manifest,
            "Process 'points-award' names the service 'ordering', which is no service of this manifest");
    }

    [Fact]
    public void A_process_of_a_service_with_no_url_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        manifest["services"]![1]!.AsObject().Remove("url");

        ShouldRefuse(manifest, "Process 'Points.Expiry' names the service 'points', which has no url");
    }

    [Fact]
    public void A_read_outside_its_services_gateway_prefix_is_a_refusal()
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["read"] = "/api/v1/orders/{id}/award";

        ShouldRefuse(
            manifest,
            "Process 'points-award' read '/api/v1/orders/{id}/award' is not under 'loyalty' gatewayPrefix");
    }

    [Fact]
    public void A_read_a_platform_get_route_takes_first_is_a_refusal_though_its_prefix_takes_no_get()
    {
        // A POST-only prefix under the platform's GET catch-all is no route clash, but its GET is the platform's.
        JsonObject manifest = Loyalty();
        manifest["services"]![0]!["gatewayPrefix"] = "/api/v1/payments/loyalty/";
        manifest["routes"]![0]!["method"] = "POST";
        manifest["routes"]![0]!["prefix"] = "/api/v1/payments/loyalty/";
        Row(manifest)["read"] = "/api/v1/payments/loyalty/{id}";

        ShouldRefuse(
            manifest,
            "Process 'points-award' read '/api/v1/payments/loyalty/{id}' is a GET a platform route takes");
    }

    [Fact]
    public async Task The_fakes_answer_each_process_read_404_no_instance_kept_on_its_url_and_through_the_gateway()
    {
        StackServices stack = new(Read(Loyalty()));
        AdminOptions options = new();
        using HttpClient client = new(new FakePlatformHandler(
            options,
            new FakeOrders(new FakeTimeProvider(DateTimeOffset.UnixEpoch)),
            stack));

        foreach (ManifestProcess process in stack.Processes)
        {
            using HttpRequestMessage request = new(
                HttpMethod.Get,
                stack.ProcessUrl(process, options).Replace(ManifestProcess.IdSegment, OrderId));
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                TokenServiceTests.Jwt("""{"permission":["orders:write"]}"""));

            using HttpResponseMessage response = await client.SendAsync(request, Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, process.Name);
        }

        // Any other path on the service's own url is answered as it was before the process was named.
        using HttpResponseMessage other = await client.GetAsync("http://localhost:5111/expiries", Ct);
        other.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
