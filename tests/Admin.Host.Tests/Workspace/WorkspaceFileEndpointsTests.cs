using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Admin.Host.Tests.TestSupport;
using Admin.Host.Workspace;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Admin.Host.Tests.Workspace;

/// <summary>
/// What <c>/api/workspace</c> answers for a file already on disk, which each test writes into a directory of its own, so
/// the shared host's workspace in <see cref="WorkspaceEndpointsTests"/> is never one of them.
/// </summary>
public sealed class WorkspaceFileEndpointsTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>, IDisposable
{
    // A name outside ASCII, as an operator's profile directory may be, which a header cannot carry unescaped.
    private readonly string directory = Directory.CreateTempSubdirectory("admin-workspace-файл-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string FilePath => Path.Combine(directory, "workspace.json");

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private WebApplicationFactory<Program> Host() =>
        factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton(new WorkspaceStore(directory, TimeProvider.System))));

    private string WriteNewer()
    {
        string content = $"{{\"version\":{WorkspaceSchema.Current + 1},\"activePageId\":null,\"pages\":[]}}";
        File.WriteAllText(FilePath, content);

        return content;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static string Valid() => new JsonObject
    {
        ["version"] = WorkspaceSchema.Current,
        ["activePageId"] = null,
        ["pages"] = new JsonArray(),
    }.ToJsonString();

    [Fact]
    public async Task A_newer_consoles_file_is_a_409_on_every_route_and_is_still_there_after_them_all()
    {
        string content = WriteNewer();
        using WebApplicationFactory<Program> host = Host();
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage get = await client.GetAsync("/api/workspace", Ct);
        using HttpResponseMessage export = await client.GetAsync("/api/workspace/export", Ct);
        using HttpRequestMessage put = new(HttpMethod.Put, "/api/workspace") { Content = Json(Valid()) };
        put.Headers.TryAddWithoutValidation("If-Match", "\"anything\"");
        using HttpResponseMessage saved = await client.SendAsync(put, Ct);
        using HttpResponseMessage imported = await client.PostAsync("/api/workspace/import", Json(Valid()), Ct);

        foreach (HttpResponseMessage response in new[] { get, export, saved, imported })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            string problem = await response.Content.ReadAsStringAsync(Ct);
            JsonNode.Parse(problem)!["detail"]!.GetValue<string>().ShouldContain(FilePath);
        }

        File.ReadAllText(FilePath).ShouldBe(content);
        Directory.GetFiles(directory).Select(Path.GetFileName).ShouldBe(["workspace.json"]);
    }

    [Fact]
    public async Task A_corrupt_file_is_kept_aside_and_the_get_that_moved_it_says_where()
    {
        File.WriteAllText(FilePath, "not json {");
        using WebApplicationFactory<Program> host = Host();
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage first = await client.GetAsync("/api/workspace", Ct);
        using HttpResponseMessage second = await client.GetAsync("/api/workspace", Ct);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        string aside = Uri.UnescapeDataString(first.Headers.GetValues(WorkspaceEndpoints.KeptAsideHeader).Single());
        File.ReadAllText(aside).ShouldBe("not json {");
        File.Exists(FilePath).ShouldBeFalse();
        second.Headers.Contains(WorkspaceEndpoints.KeptAsideHeader).ShouldBeFalse();
    }
}
