using System.Text.Json.Nodes;
using Admin.Host.Api;
using Admin.Host.Assistant;
using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The adopter manifest's loader (adopter manifest design §5) and the merged service list its readers take (§6), with
/// an invented adopter: a loyalty API and a points worker the platform has never shipped.
/// </summary>
public sealed class AdopterManifestTests : IDisposable
{
    private const string Path = "C:/adopter/console-manifest.json";

    private const string Known = "a surface the console already reaches";

    private readonly string root = Directory.CreateTempSubdirectory("admin-manifest-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    internal static JsonObject Loyalty() => new()
    {
        ["schemaVersion"] = 1,
        ["owner"] = "acme/shop-stack deploy/console-manifest.json",
        ["services"] = new JsonArray(
            new JsonObject
            {
                ["name"] = "loyalty",
                ["composeService"] = "loyalty-api",
                ["url"] = "http://localhost:5120",
                ["openApi"] = true,
                ["spanService"] = "Loyalty.Api",
                ["owner"] = "acme/shop-stack deploy/compose/services/loyalty.yml",
            },
            new JsonObject
            {
                ["name"] = "points",
                ["composeService"] = "points-worker",
                ["owner"] = "acme/shop-stack deploy/compose/services/points.yml",
            }),
    };

    private static ManifestLoad Read(JsonObject manifest, AdminOptions? options = null) =>
        AdopterManifest.Read(Path, manifest.ToJsonString(), options ?? new AdminOptions());

    private static string ErrorOf(string json) =>
        AdopterManifest.Read(Path, json, new AdminOptions()).Errors.ShouldHaveSingleItem();

    private static JsonObject Service(JsonObject manifest, int index = 0) => manifest["services"]![index]!.AsObject();

    private static void ShouldRefuse(JsonObject manifest, string reason, AdminOptions? options = null)
    {
        ManifestLoad load = Read(manifest, options);

        load.State.ShouldBe(ManifestState.Refused);
        load.Services.ShouldBeEmpty();
        load.Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Errors));
        new StackServices(load).All.ShouldBe(PlatformServices.All);
    }

    [Fact]
    public void No_key_is_no_manifest_and_leaves_the_platforms_rows_alone()
    {
        ManifestLoad load = AdopterManifest.Load(new AdminOptions(), root);

        load.ShouldBe(ManifestLoad.None);
        new StackServices(load).All.ShouldBe(PlatformServices.All);
        StackServices.Platform.All.ShouldBe(PlatformServices.All);
    }

    [Fact]
    public void A_key_naming_no_file_is_refused_not_absent()
    {
        ManifestLoad load = AdopterManifest.Load(new AdminOptions { ServiceManifest = "missing.json" }, root);

        load.State.ShouldBe(ManifestState.Refused);
        load.Path.ShouldBe(System.IO.Path.Combine(root, "missing.json"));
        load.Errors.ShouldHaveSingleItem().ShouldContain("Admin:ServiceManifest");
    }

    [Fact]
    public void A_file_over_the_size_bound_is_refused_unread()
    {
        File.WriteAllText(System.IO.Path.Combine(root, "big.json"), new string(' ', AdopterManifest.MaxBytes + 1));

        AdopterManifest.Load(new AdminOptions { ServiceManifest = "big.json" }, root)
            .Errors.ShouldHaveSingleItem().ShouldContain("bytes");
    }

    [Fact]
    public void A_loaded_manifest_puts_the_platforms_rows_first_and_its_own_after_in_file_order()
    {
        File.WriteAllText(System.IO.Path.Combine(root, "manifest.json"), Loyalty().ToJsonString());

        ManifestLoad load = AdopterManifest.Load(new AdminOptions { ServiceManifest = "manifest.json" }, root);
        StackServices stack = new(load);

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        stack.All.Take(PlatformServices.All.Length).ShouldBe(PlatformServices.All);
        stack.All.Skip(PlatformServices.All.Length).Select(s => s.Name).ShouldBe(["loyalty", "points"]);
        stack.WithUrl.Last().Url!(new AdminOptions()).ShouldBe("http://localhost:5120");
        stack.WithOpenApi.Last().Name.ShouldBe("loyalty");
        stack.All[^1].Url.ShouldBeNull();
    }

    [Fact]
    public void Every_failure_is_collected_so_one_refusal_names_them_all()
    {
        JsonObject manifest = Loyalty();
        manifest["schemaVersion"] = 3;
        Service(manifest)["name"] = "catalog";
        Service(manifest, 1)["colour"] = "blue";

        Read(manifest).Errors.Count.ShouldBe(3);
    }

    [Fact]
    public void Shape_is_checked()
    {
        ErrorOf("{ // no comments\n}").ShouldContain("not JSON");
        ErrorOf("[]").ShouldContain("not a JSON object");
        ErrorOf("""{"schemaVersion":1,"owner":"a","owner":"b"}""").ShouldContain("twice");

        JsonObject version = Loyalty();
        version["schemaVersion"] = 3;
        ShouldRefuse(version, "schemaVersion");

        JsonObject unknown = Loyalty();
        Service(unknown)["password"] = "hunter2";
        ShouldRefuse(unknown, "unknown key 'password'");

        JsonObject owner = Loyalty();
        owner.Remove("owner");
        ShouldRefuse(owner, "has no owner");

        JsonObject name = Loyalty();
        Service(name)["name"] = "Loyalty API";
        ShouldRefuse(name, "lower-case");

        JsonObject compose = Loyalty();
        Service(compose)["composeService"] = "loyalty;rm";
        ShouldRefuse(compose, "lower-case");

        JsonObject flag = Loyalty();
        Service(flag)["openApi"] = "yes";
        ShouldRefuse(flag, "openApi");

        JsonObject document = Loyalty();
        Service(document, 1)["openApi"] = true;
        ShouldRefuse(document, "no url");

        JsonObject longText = Loyalty();
        Service(longText)["owner"] = new string('a', AdopterManifest.MaxString + 1);
        ShouldRefuse(longText, "characters");

        JsonObject many = Loyalty();
        JsonArray rows = [];
        for (int i = 0; i <= AdopterManifest.MaxServices; i++)
        {
            rows.Add(new JsonObject { ["name"] = $"svc{i}", ["composeService"] = $"svc{i}", ["owner"] = "o" });
        }

        many["services"] = rows;
        ShouldRefuse(many, "at most");
    }

    [Theory]
    [InlineData("http://example.com:5120")]
    [InlineData("http://127.1:5120")]
    [InlineData("http://LOCALHOST:5120")]
    [InlineData("http://0.0.0.0:5120")]
    [InlineData("http://user@localhost:5120")]
    [InlineData("http://localhost:5120/api")]
    [InlineData("http://localhost:5120/?q=1")]
    [InlineData("http://localhost:5120#top")]
    [InlineData("ftp://localhost:5120")]
    [InlineData("localhost:5120")]
    [InlineData("http://localhost:0")]
    [InlineData("http://localhost:70000")]
    [InlineData("http://localhost:")]
    public void A_url_off_loopback_as_written_is_refused(string url)
    {
        JsonObject manifest = Loyalty();
        Service(manifest)["url"] = url;

        ShouldRefuse(manifest, "is not http(s) on localhost");
    }

    [Theory]
    [InlineData("http://localhost:5120", 5120)]
    [InlineData("https://127.0.0.1:5120/", 5120)]
    [InlineData("http://[::1]:5120", 5120)]
    [InlineData("http://localhost", 80)]
    [InlineData("https://localhost/", 443)]
    public void A_loopback_url_reads_its_port(string url, int port) => AdopterManifest.PortOf(url).ShouldBe(port);

    [Theory]
    [InlineData("http://localhost:8025")] // the mail sink, which spec §8 keeps off the proxy
    [InlineData("https://127.0.0.1:8080")] // Keycloak, on another loopback spelling and scheme
    [InlineData("http://[::1]:5102")] // Catalog's own surface
    [InlineData("http://localhost:5300")] // the console itself
    public void A_url_on_a_surface_the_host_already_knows_is_refused(string url)
    {
        JsonObject manifest = Loyalty();
        Service(manifest)["url"] = url;

        ShouldRefuse(manifest, Known);
    }

    [Fact]
    public void A_moved_surface_is_known_where_configuration_puts_it()
    {
        JsonObject manifest = Loyalty();

        ShouldRefuse(manifest, Known, new AdminOptions { GrafanaUrl = "http://localhost:5120" });
        ShouldRefuse(manifest, Known, new AdminOptions { Port = 5120 });
    }

    [Fact]
    public void Two_rows_on_one_port_are_refused()
    {
        JsonObject manifest = Loyalty();
        Service(manifest, 1)["url"] = "http://127.0.0.1:5120";

        ShouldRefuse(manifest, "which 'loyalty' holds");
    }

    [Theory]
    [InlineData("name", "catalog")]
    [InlineData("composeService", "ordering-api")]
    [InlineData("spanService", "Shipping.Worker")]
    [InlineData("name", "keycloak")] // a probe row's
    [InlineData("name", "simulator")] // a curated operation group's
    public void A_name_the_platform_has_is_a_clash(string field, string value)
    {
        JsonObject manifest = Loyalty();
        Service(manifest)[field] = value;

        ShouldRefuse(manifest, $"{field} '{value}' is already the host's");
    }

    [Fact]
    public void A_name_another_row_has_is_a_clash()
    {
        JsonObject manifest = Loyalty();
        Service(manifest, 1)["composeService"] = "loyalty-api";

        ShouldRefuse(manifest, "composeService 'loyalty-api' is named twice");
    }

    [Fact]
    public void Half_a_surrogate_pair_in_a_manifest_is_refused_rather_than_thrown()
    {
        string text = Loyalty().ToJsonString().Replace("\"loyalty\"", "\"\\ud800\"", StringComparison.Ordinal);
        File.WriteAllText(System.IO.Path.Combine(root, "half.json"), text);

        AdopterManifest.Load(new AdminOptions { ServiceManifest = "half.json" }, root).State
            .ShouldBe(ManifestState.Refused);
    }

    [Fact]
    public void A_reference_to_a_service_row_that_failed_is_not_called_unknown_beside_the_rows_own_error()
    {
        JsonObject manifest = AdopterManifestQueuesRoutesTests.Loyalty();
        Service(manifest, 1)["composeService"] = "not a name";

        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Errors.ShouldHaveSingleItem().ShouldContain("composeService");
    }

    [Fact]
    public void A_service_whose_route_row_failed_is_still_one_a_queue_may_name()
    {
        JsonObject manifest = AdopterManifestQueuesRoutesTests.Loyalty();
        manifest["queues"]![0]!["service"] = "loyalty";
        manifest["routes"]![0]!["policy"] = null;

        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Errors.ShouldHaveSingleItem().ShouldContain("policy");
    }

    [Fact]
    public void A_gateway_prefix_names_a_route_this_manifest_does_not_carry()
    {
        JsonObject manifest = Loyalty();
        Service(manifest)["gatewayPrefix"] = "/api/v1/loyalty/";

        ShouldRefuse(manifest, "is no route of this manifest");
    }

    [Fact]
    public void The_readers_take_the_merged_list()
    {
        StackServices stack = new(Read(Loyalty()));

        CuratedOperations.All(new AdminOptions(), stack)
            .ShouldContain(o => o.Id == "health:loyalty" && o.Url == "http://localhost:5120/health/ready");
        CuratedOperations.All(new AdminOptions()).ShouldNotContain(o => o.Id == "health:loyalty");
        new AssistantOptions { PlatformReads = ["loyalty"] }.PlatformReadServices(stack).ShouldBe(["loyalty"]);
        Should.Throw<InvalidOperationException>(
            () => new AssistantOptions { PlatformReads = ["loyalty"] }.PlatformReadServices());
    }
}
