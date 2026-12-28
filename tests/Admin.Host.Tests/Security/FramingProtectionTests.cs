using System.Net;
using System.Security.Cryptography;
using System.Text;
using Admin.Host.Security;
using Admin.Host.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;

namespace Admin.Host.Tests.Security;

public sealed class FramingProtectionTests : IClassFixture<AdminHostFactory>
{
    private readonly AdminHostFactory factory;
    private readonly HttpClient client;

    public FramingProtectionTests(AdminHostFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
    }

    private static void ForbidsFraming(HttpResponseMessage response)
    {
        string policy = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
        policy.Split("; ").ShouldContain("frame-ancestors 'none'");
        policy.Split("; ").ShouldContain(d => d.StartsWith("script-src 'self'", StringComparison.Ordinal));
        response.Headers.GetValues("X-Frame-Options").ShouldBe(["DENY"]);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }

    [Theory]
    [InlineData("/api/config")]
    [InlineData("/api/no-such-endpoint")]
    public async Task Every_api_response_forbids_framing_the_console(string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        ForbidsFraming(response);
    }

    [Fact]
    public async Task A_refused_cross_site_request_forbids_framing_too()
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", "https://evil.example");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ForbidsFraming(response);
    }

    /// <summary>
    /// With a build present the SPA is served by the static files and by a fallback endpoint: each must carry the
    /// headers, a deep link included.
    /// </summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/jobs")]
    [InlineData("/stack/frontend")]
    public async Task The_served_spa_forbids_framing_the_console(string path)
    {
        string webRoot = Directory.CreateTempSubdirectory("admin-webroot-").FullName;

        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(webRoot, "index.html"),
                "<!doctype html><title>console</title>",
                TestContext.Current.CancellationToken);
            using WebApplicationFactory<Program> built = factory.WithWebHostBuilder(builder => builder.UseSetting(
                "Admin:WebRoot",
                webRoot));
            using HttpClient builtClient = built.CreateClient();

            using HttpResponseMessage response = await builtClient.GetAsync(path, TestContext.Current.CancellationToken);

            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("<title>console</title>");
            ForbidsFraming(response);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    /// <summary>
    /// The served index.html's inline script is admitted by its own hash, and a rebuild under a running host is served
    /// with the new one: a stale hash would leave the console unstyled.
    /// </summary>
    [Fact]
    public async Task The_policy_admits_the_built_index_inline_script_by_its_hash_and_follows_a_rebuild()
    {
        string webRoot = Directory.CreateTempSubdirectory("admin-webroot-").FullName;
        string index = Path.Combine(webRoot, ContentSecurityPolicy.IndexFile);

        try
        {
            await WriteIndexAsync(index, "first()");
            using WebApplicationFactory<Program> built =
                factory.WithWebHostBuilder(builder => builder.UseSetting("Admin:WebRoot", webRoot));
            using HttpClient builtClient = built.CreateClient();

            (await PolicyAsync(builtClient, "/")).ShouldBe(ContentSecurityPolicy.For([Sha256("first()")]));

            await WriteIndexAsync(index, "second(1)");
            string rebuilt = ContentSecurityPolicy.For([Sha256("second(1)")]);

            (await PolicyAsync(builtClient, "/jobs")).ShouldBe(rebuilt);
            (await PolicyAsync(builtClient, "/api/config")).ShouldBe(rebuilt);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    private static async Task<string> PolicyAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        return response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
    }

    private static Task WriteIndexAsync(string index, string script) =>
        File.WriteAllTextAsync(
            index,
            $"<!doctype html><title>console</title><script>{script}</script>",
            TestContext.Current.CancellationToken);

    private static string Sha256(string script) =>
        "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
}
