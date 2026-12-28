using System.Net.Http.Json;
using System.Text.Json;
using Admin.Host.Api;
using Admin.Host.Assistant;
using Admin.Host.Config;
using Admin.Host.Stack;
using Admin.Host.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The invented adopter's manifest on a FakePlatform host (adopter manifest design §6 and §8): its service is probed,
/// catalogued, proxied and offered to the assistant, and a refused manifest leaves the host on the platform's rows.
/// </summary>
public sealed class AdopterManifestHostTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>, IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("admin-manifest-host-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private WebApplicationFactory<Program> Host(string manifest, params (string Key, string Value)[] settings)
    {
        string path = Path.Combine(root, "console-manifest.json");
        File.WriteAllText(path, manifest);

        return factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Admin:ServiceManifest", path);

            foreach ((string key, string value) in settings)
            {
                b.UseSetting(key, value);
            }
        });
    }

    [Fact]
    public async Task A_loaded_manifests_service_is_probed_catalogued_proxied_and_offered_to_the_assistant()
    {
        using WebApplicationFactory<Program> host = Host(
            AdopterManifestTests.Loyalty().ToJsonString(),
            ("Admin:Assistant:PlatformReads:0", "loyalty"));

        host.Services.GetRequiredService<StackServices>().Manifest.State.ShouldBe(ManifestState.Loaded);

        IReadOnlyList<Reachability> probed = await host.Services.GetRequiredService<PlatformProbe>().ProbeAsync(Ct);
        probed.ShouldContain(r => r.Name == "loyalty" && r.Url == "http://localhost:5120/health/ready" && r.Up);

        ApiCatalogView catalogue = await host.Services.GetRequiredService<ApiCatalog>().GetAsync(Ct);
        catalogue.Sources.ShouldContain(
            s => s.Name == "loyalty" && s.Available,
            string.Join(", ", catalogue.Sources.Select(s => $"{s.Name}: {s.Error}")));
        catalogue.Operations.ShouldContain(o => o.Id == "health:loyalty");

        host.Services.GetRequiredService<RequestProxy>()
            .Validate(new ProxyRequest("GET", "http://localhost:5120/health/ready", null, null, null, null))
            .ShouldBeNull();

        // The assistant starts with a manifest service among its platform reads rather than refusing the key.
        _ = host.Services.GetRequiredService<AssistantRuntime>();
    }

    [Fact]
    public async Task A_refused_manifest_leaves_the_host_on_the_platforms_rows()
    {
        using WebApplicationFactory<Program> host = Host("""
            {"schemaVersion":1,"owner":"o",
             "services":[{"name":"x","composeService":"x","url":"http://example.com:5120","owner":"o"}]}
            """);

        StackServices stack = host.Services.GetRequiredService<StackServices>();
        stack.Manifest.State.ShouldBe(ManifestState.Refused);
        stack.All.ShouldBe(PlatformServices.All);

        IReadOnlyList<Reachability> probed = await host.Services.GetRequiredService<PlatformProbe>().ProbeAsync(Ct);
        probed.ShouldNotContain(r => r.Name == "x");
        host.Services.GetRequiredService<RequestProxy>()
            .Validate(new ProxyRequest("GET", "http://example.com:5120/", null, null, null, null))
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task The_manifest_read_says_absent_with_none_named()
    {
        using HttpClient client = factory.CreateClient();

        JsonElement read = await client.GetFromJsonAsync<JsonElement>("/api/manifest", Ct);

        read.GetProperty("state").GetString().ShouldBe("absent");
        read.GetProperty("path").ValueKind.ShouldBe(JsonValueKind.Null);
        read.GetProperty("counts").GetProperty("services").GetInt32().ShouldBe(0);
        read.GetProperty("errors").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task The_manifest_read_counts_a_loaded_manifests_rows()
    {
        using WebApplicationFactory<Program> host = Host(AdopterManifestSpansTests.Loyalty().ToJsonString());
        using HttpClient client = host.CreateClient();

        JsonElement read = await client.GetFromJsonAsync<JsonElement>("/api/manifest", Ct);

        read.GetProperty("state").GetString().ShouldBe("loaded");
        read.GetProperty("path").GetString().ShouldBe(Path.Combine(root, "console-manifest.json"));
        JsonElement counts = read.GetProperty("counts");
        counts.GetProperty("services").GetInt32().ShouldBe(2);
        counts.GetProperty("queues").GetInt32().ShouldBe(0);
        counts.GetProperty("routes").GetInt32().ShouldBe(0);
        counts.GetProperty("spans").GetInt32().ShouldBe(1);
        read.GetProperty("errors").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task The_manifest_read_names_the_path_and_every_failure_of_a_refused_one()
    {
        using WebApplicationFactory<Program> host = Host("""
            {"schemaVersion":1,"owner":"o",
             "services":[{"name":"x","composeService":"x","url":"http://example.com:5120","owner":"o"}],
             "queues":[{"name":"q"}]}
            """);
        using HttpClient client = host.CreateClient();

        JsonElement read = await client.GetFromJsonAsync<JsonElement>("/api/manifest", Ct);

        read.GetProperty("state").GetString().ShouldBe("refused");
        read.GetProperty("path").GetString().ShouldBe(Path.Combine(root, "console-manifest.json"));
        read.GetProperty("counts").GetProperty("services").GetInt32().ShouldBe(0);
        string[] errors = [.. read.GetProperty("errors").EnumerateArray().Select(e => e.GetString()!)];
        errors.ShouldBe(host.Services.GetRequiredService<StackServices>().Manifest.Errors);
        errors.Length.ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task A_loaded_manifests_services_are_named_on_the_stack_read_and_drawn_on_the_platform_map()
    {
        using WebApplicationFactory<Program> host = Host(AdopterManifestTests.Loyalty().ToJsonString());
        using HttpClient client = host.CreateClient();

        JsonElement stack = await client.GetFromJsonAsync<JsonElement>("/api/stack", Ct);
        JsonElement[] rows = [.. stack.GetProperty("backend").GetProperty("services").EnumerateArray()];
        JsonElement loyalty = rows.Single(r => r.GetProperty("service").GetString() == "loyalty-api");
        loyalty.GetProperty("name").GetString().ShouldBe("loyalty");
        loyalty.GetProperty("state").GetString().ShouldBe("running");
        rows.Single(r => r.GetProperty("service").GetString() == "points-worker")
            .GetProperty("name").GetString().ShouldBe("points");
        rows.Single(r => r.GetProperty("service").GetString() == "catalog-api")
            .GetProperty("name").GetString().ShouldBe("catalog");
        rows.Single(r => r.GetProperty("service").GetString() == "sql")
            .GetProperty("name").ValueKind.ShouldBe(JsonValueKind.Null);

        JsonElement map = await client.GetFromJsonAsync<JsonElement>("/api/platform/map", Ct);
        string?[] drawn =
            [.. map.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("name").GetString())];
        drawn.ShouldBe([.. PlatformServices.All.Select(s => s.Name), "loyalty", "points"]);
    }
}
