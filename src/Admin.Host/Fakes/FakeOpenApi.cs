using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Admin.Host.Api;

namespace Admin.Host.Fakes;

/// <summary>
/// The four services' <c>/openapi/v1.json</c>, which need a bearer token as the real ones do, each a recording
/// (<see cref="FixtureRecordings"/>). Once Catalog has a baseline, its document has moved:
/// <c>PublishProductCommand</c> gains <c>description</c>, a field the fake adds and the platform does not have,
/// so the API screen has a change to report (spec §5.7). Keyed on the baseline rather than on a fetch count, so
/// two hosts fetching at once can only ever baseline the recorded document.
/// </summary>
internal static class FakeOpenApi
{
    /// <summary>
    /// FakePlatform's baselines, one store for every fake host in the process and fresh per process, so a later
    /// run never inherits an accepted baseline and a fake document never becomes a real service's.
    /// </summary>
    public static readonly OpenApiBaselines Baselines =
        new(Path.Combine(Path.GetTempPath(), $"blueprint-admin-fake-{Guid.NewGuid():N}"), TimeProvider.System);

    /// <summary>An OpenAPI document with no paths, behind the same bearer check as a recorded one.</summary>
    public static HttpResponseMessage Empty(HttpRequestMessage request) =>
        string.Equals(request.Headers.Authorization?.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? FakeHttp.Json(HttpStatusCode.OK, """{"openapi":"3.0.1","info":{"title":"f","version":"1"},"paths":{}}""")
            : new HttpResponseMessage(HttpStatusCode.Unauthorized);

    public static HttpResponseMessage Document(HttpRequestMessage request, string service)
    {
        // Authentication schemes ignore case (RFC 9110 §11.1), as the services' JWT bearer handler does.
        if (!string.Equals(request.Headers.Authorization?.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"openapi-{service}.json")!;
        using StreamReader reader = new(stream);
        string document = reader.ReadToEnd();

        if (service == "catalog" && Baselines.Has(service))
        {
            JsonNode moved = JsonNode.Parse(document)!;
            moved["components"]!["schemas"]!["PublishProductCommand"]!["properties"]!.AsObject()["description"] =
                new JsonObject { ["type"] = "string" };
            document = moved.ToJsonString();
        }

        return FakeHttp.Json(HttpStatusCode.OK, document);
    }
}
