using System.Net;
using Admin.Host.Fakes;
using Admin.Host.Tests.TestSupport;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Admin.Host.Tests.Security;

public sealed class LoopbackOriginGuardTests : IClassFixture<AdminHostFactory>
{
    private readonly AdminHostFactory factory;
    private readonly HttpClient client;

    public LoopbackOriginGuardTests(AdminHostFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
    }

    private FakeProcessRunner Runner => factory.Services.GetRequiredService<FakeProcessRunner>();

    [Fact]
    public async Task A_post_from_a_foreign_origin_is_forbidden_and_starts_no_job()
    {
        int startedBefore = Runner.Started.Count;
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", "https://evil.example");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Runner.Started.Count.ShouldBe(startedBefore);
    }

    [Fact]
    public async Task A_cross_site_fetch_is_forbidden_and_starts_no_job()
    {
        int startedBefore = Runner.Started.Count;
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Runner.Started.Count.ShouldBe(startedBefore);
    }

    [Fact]
    public async Task A_same_site_fetch_from_another_port_is_forbidden_and_starts_no_job()
    {
        int startedBefore = Runner.Started.Count;
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", "http://localhost:3000");
        request.Headers.Add("Sec-Fetch-Site", "same-site");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Runner.Started.Count.ShouldBe(startedBefore);
    }

    [Theory]
    [InlineData("/api/stack/doctor")]
    [InlineData("/api/stack/frontend/device-reads")]
    [InlineData("/api/runbooks")]
    [InlineData("/api/catalog/operations")]
    [InlineData("/api/mail/messages/abc")]
    public async Task A_navigation_no_page_began_is_forbidden_and_starts_no_process(string path)
    {
        int startedBefore = Runner.Started.Count;
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Add("Sec-Fetch-Site", "none");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Runner.Started.Count.ShouldBe(startedBefore);
    }

    [Fact]
    public async Task A_navigation_no_page_began_still_opens_the_console_itself()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/");
        request.Headers.Add("Sec-Fetch-Site", "none");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("http://localhost:3000")]
    [InlineData("https://localhost")]
    [InlineData("http://127.0.0.1")]
    public async Task Another_loopback_origin_without_fetch_metadata_is_forbidden_and_starts_no_job(string origin)
    {
        int startedBefore = Runner.Started.Count;
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", origin);

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Runner.Started.Count.ShouldBe(startedBefore);
    }

    [Fact]
    public async Task A_post_from_the_consoles_own_origin_without_fetch_metadata_is_accepted()
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5301")]
    [InlineData("http://localhost:5300")]
    [InlineData("http://[::1]:5300")]
    public async Task A_post_from_a_loopback_origin_is_accepted(string origin)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Sec-Fetch-Site", "same-origin");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task A_request_for_a_foreign_host_name_is_rejected_by_host_filtering()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/config");
        request.Headers.Host = "evil.example";

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Configuring_AllowedHosts_to_any_host_still_rejects_a_foreign_host_name()
    {
        using WebApplicationFactory<Program> widened = factory.WithWebHostBuilder(builder => builder.UseSetting(
            "AllowedHosts",
            "*"));
        using HttpClient widenedClient = widened.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/config");
        request.Headers.Host = "evil.example";

        using HttpResponseMessage response = await widenedClient.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void Allowed_hosts_are_the_loopback_names_only()
    {
        factory.Services.GetRequiredService<IOptions<HostFilteringOptions>>().Value.AllowedHosts.ShouldBe(
            [
                "127.0.0.1",
                "localhost",
                "[::1]"
            ]);
    }
}
