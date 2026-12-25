using System.Net;
using System.Text;
using System.Text.Json;
using Admin.Host.Api;
using Admin.Host.Config;
using Admin.Host.Identity;
using Admin.Host.Tests.Identity;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A manifest service's OpenAPI operations with no gateway prefix: sent to its own URL with no gateway policy,
/// never to the gateway, where a path under a platform prefix would reach that platform service.
/// </summary>
public sealed class AdopterManifestCatalogTests : IDisposable
{
    // A path the Ordering route also covers through the gateway.
    private const string Document = """{"paths":{"/v1/orders/{id}":{"get":{"operationId":"GetPoints"}}}}""";

    private readonly string dataDir = Directory.CreateTempSubdirectory("admin-manifest-openapi-").FullName;

    public void Dispose() => Directory.Delete(dataDir, recursive: true);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public void The_reader_sends_a_service_the_gateway_does_not_front_to_its_own_url()
    {
        using JsonDocument document = JsonDocument.Parse(Document);

        ApiOperation get = OpenApiReader
            .Read(
                "loyalty",
                document.RootElement,
                "http://localhost:5000",
                StackServices.Platform,
                "http://localhost:5120/")
            .ShouldHaveSingleItem();

        get.Url.ShouldBe("http://localhost:5120/v1/orders/{id}");
        get.EdgePolicy.ShouldBe(GatewayRoutes.Direct);
    }

    // The console's bodies are the platform's, so a shared operationId gives a manifest service none of them.
    [Fact]
    public void The_reader_keeps_a_manifest_services_own_example_where_the_platform_shares_its_operation_id()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {"paths":{"/v1/points":{"post":{"operationId":"PlaceOrder",
              "requestBody":{"content":{"application/json":{"example":{"points":7}}}}}}}}
            """);

        ApiOperation place = OpenApiReader
            .Read(
                "loyalty",
                document.RootElement,
                "http://localhost:5000",
                StackServices.Platform,
                "http://localhost:5120/")
            .ShouldHaveSingleItem();

        JsonElement body = JsonDocument.Parse(place.ExampleBody!).RootElement;
        body.GetProperty("points").GetInt32().ShouldBe(7);
        place.HasCommandId.ShouldBeFalse();
    }

    [Fact]
    public async Task The_catalogue_sends_a_manifest_services_operations_to_its_own_url()
    {
        string manifest = AdopterManifestTests.Loyalty().ToJsonString();
        ManifestLoad load = AdopterManifest.Read("manifest.json", manifest, new AdminOptions());
        ScriptedHandler handler = new(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
                ? Json($$"""{"access_token":"{{TokenServiceTests.Jwt("{}")}}","expires_in":300}""")
                : request.RequestUri.ToString() == "http://localhost:5120/openapi/v1.json"
                    ? Json(Document)
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        HttpClient http = new(handler);
        TokenService tokens = new(http, options, TimeProvider.System);
        using ApiCatalog catalog =
            new(http, tokens, options, new OpenApiBaselines(dataDir, TimeProvider.System), new StackServices(load));

        ApiCatalogView view = await catalog.GetAsync(TestContext.Current.CancellationToken);

        ApiOperation points = view.Operations.Single(o => o.Id == "loyalty:GetPoints");
        points.Url.ShouldBe("http://localhost:5120/v1/orders/{id}");
        points.EdgePolicy.ShouldBe(GatewayRoutes.Direct);
    }
}
