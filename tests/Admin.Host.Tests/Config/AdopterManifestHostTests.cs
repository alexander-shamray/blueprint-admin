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
            AdopterManifestTests.Loyalty().ToJsonString(), ("Admin:Assistant:PlatformReads:0", "loyalty"));

        host.Services.GetRequiredService<StackServices>().Manifest.State.ShouldBe(ManifestState.Loaded);

        IReadOnlyList<Reachability> probed = await host.Services.GetRequiredService<PlatformProbe>().ProbeAsync(Ct);
        probed.ShouldContain(r => r.Name == "loyalty" && r.Url == "http://localhost:5110/health/ready" && r.Up);

        ApiCatalogView catalogue = await host.Services.GetRequiredService<ApiCatalog>().GetAsync(Ct);
        catalogue.Sources.ShouldContain(
            s => s.Name == "loyalty" && s.Available,
            string.Join(", ", catalogue.Sources.Select(s => $"{s.Name}: {s.Error}")));
        catalogue.Operations.ShouldContain(o => o.Id == "health:loyalty");

        host.Services.GetRequiredService<RequestProxy>()
            .Validate(new ProxyRequest("GET", "http://localhost:5110/health/ready", null, null, null, null))
            .ShouldBeNull();

        // The assistant starts with a manifest service among its platform reads rather than refusing the key.
        _ = host.Services.GetRequiredService<AssistantRuntime>();
    }

    [Fact]
    public async Task A_refused_manifest_leaves_the_host_on_the_platforms_rows()
    {
        using WebApplicationFactory<Program> host = Host("""
            {"schemaVersion":1,"owner":"o",
             "services":[{"name":"x","composeService":"x","url":"http://example.com:5110","owner":"o"}]}
            """);

        StackServices stack = host.Services.GetRequiredService<StackServices>();
        stack.Manifest.State.ShouldBe(ManifestState.Refused);
        stack.All.ShouldBe(PlatformServices.All);

        IReadOnlyList<Reachability> probed = await host.Services.GetRequiredService<PlatformProbe>().ProbeAsync(Ct);
        probed.ShouldNotContain(r => r.Name == "x");
        host.Services.GetRequiredService<RequestProxy>()
            .Validate(new ProxyRequest("GET", "http://example.com:5110/", null, null, null, null))
            .ShouldNotBeNull();
    }
}
