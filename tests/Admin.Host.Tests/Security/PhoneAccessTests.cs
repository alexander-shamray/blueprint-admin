using System.Net;
using System.Text.Json;
using Admin.Host.Compose;
using Admin.Host.Jobs;
using Admin.Host.Security;
using Admin.Host.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Admin.Host.Tests.Security;

/// <summary>The phone's address (spec §8), asked with the headers <c>tailscale serve</c> adds.</summary>
public sealed class PhoneAccessTests : IClassFixture<AdminHostFactory>, IDisposable
{
    private const string Name = "console.example.ts.net";

    private static readonly string[] Reads =
    [
        "/api/broker/queues",
        "/api/config",
        "/api/jobs",
        "/api/jobs/{id}",
        "/api/jobs/{id}/stream",
        "/api/platform/map",
        "/api/stack",
        "/api/telemetry/alerts",
        "/api/telemetry/health",
        "/api/telemetry/outbox",
        "/api/trace/{correlationId}",
    ];

    private readonly AdminHostFactory unset;
    private readonly WebApplicationFactory<Program> factory;
    private readonly HttpClient client;

    public PhoneAccessTests(AdminHostFactory unset)
    {
        this.unset = unset;
        factory = WithPhone(Name);
        client = factory.CreateClient();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task Every_mapped_api_route_off_the_list_is_refused_with_a_sentence_that_says_so()
    {
        List<(string Method, string Route)> mapped = [.. MappedApiRoutes()];

        // A route added to the host is refused here until this list and PhoneAccess.Reads both name it.
        mapped.Where(m => m.Method == "GET").Select(m => m.Route).Intersect(Reads).Order().ShouldBe(Reads.Order());
        PhoneAccess.Reads.Order().ShouldBe(Reads.Order());
        mapped.Count.ShouldBeGreaterThan(Reads.Length);

        foreach ((string method, string route) in mapped.Where(m => m.Method != "GET" || !Reads.Contains(m.Route)))
        {
            using HttpResponseMessage response = await SendAsync(client, method, Filled(route));

            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {route}");
            string said = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            said.ShouldContain("only reads, from a closed list");
        }
    }

    [Fact]
    public async Task Every_listed_read_is_admitted_and_refused_to_every_writing_method()
    {
        foreach (string route in Reads)
        {
            using HttpResponseMessage read = await SendAsync(client, "GET", Filled(route));

            read.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, route);

            foreach (string method in new[] { "POST", "PUT", "DELETE", "PATCH", "HEAD" })
            {
                using HttpResponseMessage write = await SendAsync(client, method, Filled(route));

                write.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {route}");
            }
        }
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/nope")]
    [InlineData("/API/transcript")]
    [InlineData("/api/stack/../transcript")]
    [InlineData("/api/%74ranscript")]
    [InlineData("/api/stack/doctor/")]
    public async Task No_spelling_of_a_path_reaches_a_route_off_the_list(string path)
    {
        using HttpResponseMessage response = await SendAsync(client, "GET", path);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_console_page_itself_is_not_refused()
    {
        using HttpResponseMessage response = await SendAsync(
            client,
            "GET",
            "/",
            request => request.Headers.Add("Sec-Fetch-Site", "none"));

        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
        response.StatusCode.ShouldNotBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public async Task A_request_handed_on_under_a_loopback_name_is_refused_and_starts_no_job(string host)
    {
        (string, string)[] calls =
            [("POST", "/api/stack/backend/up"), ("GET", "/api/transcript"), ("GET", "/api/stack")];

        // A tailnet device chooses its Host header, and the proxy passes it on.
        foreach ((string method, string path) in calls)
        {
            using HttpResponseMessage named = await SendAsync(client, method, path, host: host);
            using HttpResponseMessage unnamed = await SendAsync(unset.CreateClient(), method, path, host: host);

            named.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            unnamed.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        factory.Services.GetRequiredService<JobRegistry>().All().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("x-forwarded-host")]
    [InlineData("X-Original-Proto")]
    [InlineData("Forwarded")]
    [InlineData("Tailscale-User-Login")]
    public async Task Any_one_header_a_proxy_adds_is_enough_to_refuse_a_loopback_name(string header)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/backend/up");
        request.Headers.Add(header, "x");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("consol.example.ts.net")]
    [InlineData("a.console.example.ts.net")]
    [InlineData("console.example.ts.net.evil.example")]
    [InlineData("example.ts.net")]
    public async Task A_near_miss_of_the_name_is_rejected_by_host_filtering(string host)
    {
        using HttpResponseMessage response = await SendAsync(client, "GET", "/api/stack", host: host);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_name_with_no_setting_is_rejected_by_host_filtering()
    {
        using HttpResponseMessage response = await SendAsync(unset.CreateClient(), "GET", "/api/stack");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Configuration_cannot_set_the_name()
    {
        using WebApplicationFactory<Program> configured = unset.WithWebHostBuilder(builder => builder
            .UseSetting("Admin:PhoneHost", Name)
            .UseSetting(PhoneAccess.Variable, Name));

        using HttpResponseMessage response = await SendAsync(configured.CreateClient(), "GET", "/api/stack");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Another_port_of_the_name_is_refused()
    {
        using HttpResponseMessage other = await SendAsync(client, "GET", "/api/stack", host: $"{Name}:8443");
        using HttpResponseMessage own = await SendAsync(client, "GET", "/api/stack", host: $"{Name}:443");

        other.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        own.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_name_set_with_its_port_is_admitted_on_that_port_alone()
    {
        using WebApplicationFactory<Program> ported = WithPhone($"{Name}:8443");
        using HttpClient portedClient = ported.CreateClient();

        using HttpResponseMessage own = await SendAsync(
            portedClient,
            "GET",
            "/api/stack",
            r => r.Headers.Add("Origin", $"https://{Name}:8443"),
            $"{Name}:8443");
        using HttpResponseMessage other = await SendAsync(portedClient, "GET", "/api/stack");

        own.StatusCode.ShouldBe(HttpStatusCode.OK);
        other.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("http")]
    [InlineData(null)]
    public async Task A_request_that_did_not_come_over_https_is_refused(string? scheme)
    {
        using HttpResponseMessage response = await SendAsync(
            client,
            "GET",
            "/api/stack",
            request =>
            {
                request.Headers.Remove("X-Forwarded-Proto");

                if (scheme is not null)
                {
                    request.Headers.Add("X-Forwarded-Proto", scheme);
                }
            });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/stack")]
    [InlineData("/api/stack")]
    public async Task A_request_at_any_other_address_is_refused_the_built_page_too(string path)
    {
        string webRoot = Directory.CreateTempSubdirectory("admin-webroot-").FullName;

        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(webRoot, "index.html"),
                "<title>console</title>",
                TestContext.Current.CancellationToken);
            using WebApplicationFactory<Program> built =
                factory.WithWebHostBuilder(builder => builder.UseSetting("Admin:WebRoot", webRoot));
            using HttpClient page = built.CreateClient();

            using HttpResponseMessage own = await SendAsync(page, "GET", path);
            using HttpResponseMessage funnel = await SendAsync(
                page,
                "GET",
                path,
                request => request.Headers.Add("Tailscale-Funnel-Request", "?1"));
            using HttpResponseMessage loopback = await SendAsync(page, "GET", path, host: "localhost");
            using HttpResponseMessage port = await SendAsync(page, "GET", path, host: $"{Name}:8443");

            own.StatusCode.ShouldBe(HttpStatusCode.OK);
            funnel.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            loopback.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            port.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public void What_a_credentials_key_holds_is_dropped_and_the_rest_of_the_answer_stands()
    {
        string read = PhoneAccess.RedactJson(
            """{"attributes":{"db.password":5,"id_token":["a"],"rows":2,"none":null},"line":"kept"}""",
            text => text);

        using JsonDocument answer = JsonDocument.Parse(read);
        JsonElement attributes = answer.RootElement.GetProperty("attributes");
        attributes.GetProperty("db.password").GetString().ShouldBe("<scrubbed>");
        attributes.GetProperty("id_token").GetString().ShouldBe("<scrubbed>");
        attributes.GetProperty("rows").GetInt32().ShouldBe(2);
        attributes.GetProperty("none").ValueKind.ShouldBe(JsonValueKind.Null);
        answer.RootElement.GetProperty("line").GetString().ShouldBe("kept");
    }

    [Theory]
    [InlineData("https://console.example.ts.net", "same-origin", true)]
    [InlineData("https://console.example.ts.net", null, true)]
    [InlineData(null, "same-origin", true)]
    [InlineData("http://console.example.ts.net", null, false)]
    [InlineData("https://console.example.ts.net:8443", null, false)]
    [InlineData("https://consol.example.ts.net", null, false)]
    [InlineData("https://localhost", null, false)]
    [InlineData("null", null, false)]
    [InlineData("https://evil.example", "cross-site", false)]
    [InlineData(null, "same-site", false)]
    [InlineData(null, "none", false)]
    public async Task Only_the_phones_own_page_may_read(string? origin, string? site, bool admitted)
    {
        using HttpResponseMessage response = await SendAsync(
            client,
            "GET",
            "/api/stack",
            request =>
            {
                if (origin is not null)
                {
                    request.Headers.Add("Origin", origin);
                }

                if (site is not null)
                {
                    request.Headers.Add("Sec-Fetch-Site", site);
                }
            });

        response.StatusCode.ShouldBe(admitted ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_phones_origin_is_still_a_foreign_one_at_a_loopback_name()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/stack");
        request.Headers.Add("Origin", $"https://{Name}");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_jobs_output_reaches_the_phone_without_its_secrets_and_the_workstation_as_it_is()
    {
        ProcessSpec spec = new("tool", ["password=hunter2hunter2"], ".");
        Job job = factory.Services.GetRequiredService<JobRegistry>().Create(spec);
        job.Append(OutputStream.Stdout, "Server=x;Password=hunter2hunter2;Encrypt=true");
        job.Append(OutputStream.Stdout, """{"user":"demo","password":"hunter2hunter2"}""");
        job.Append(OutputStream.Stdout, """{"body":"{\"access_token\":\"hunter2hunter2\"}"}""");
        job.Append(OutputStream.Stdout, "PASSWORD='hunter2hunter2");
        job.Append(OutputStream.Stdout, "the last line");
        job.MarkExited(0);

        foreach (string path in new[] { $"/api/jobs/{job.Id}", $"/api/jobs/{job.Id}/stream" })
        {
            using HttpResponseMessage phone = await SendAsync(client, "GET", path);
            string read = await phone.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            string own = await client.GetStringAsync(path, TestContext.Current.CancellationToken);

            read.ShouldNotContain("hunter2hunter2");
            read.ShouldContain("Encrypt=true");
            read.ShouldContain("demo");
            read.ShouldContain("the last line");

            foreach (string json in path.EndsWith("stream", StringComparison.Ordinal)
                ? read.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l[6..])
                : [read])
            {
                Should.NotThrow(() => JsonDocument.Parse(json).Dispose());
            }
            own.ShouldContain("hunter2hunter2");
        }

        using HttpResponseMessage list = await SendAsync(client, "GET", "/api/jobs");
        string listed = await list.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        listed.ShouldNotContain("hunter2hunter2");
    }

    [Theory]
    [InlineData("*.example.ts.net")]
    [InlineData("*")]
    [InlineData("https://console.example.ts.net")]
    [InlineData("console.example.ts.net/")]
    [InlineData("console.example.ts.net:")]
    [InlineData("console.example.ts.net:0")]
    [InlineData("console.example.ts.net:99999")]
    [InlineData("console.example.ts.net.")]
    [InlineData("console.example.ts.net;evil.example")]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public void Anything_but_one_exact_name_fails_the_start_and_names_the_setting(string value) =>
        Should.Throw<InvalidOperationException>(() => PhoneAccess.Parse(value))
            .Message.ShouldContain(PhoneAccess.Variable);

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void An_empty_setting_is_no_setting(string? value) => PhoneAccess.Parse(value).Host.ShouldBeNull();

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string method,
        string path,
        Action<HttpRequestMessage>? change = null,
        string host = Name)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), path);
        request.Headers.Host = host;
        request.Headers.Add("X-Forwarded-Host", host);
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "100.64.0.2");
        change?.Invoke(request);

        return await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
    }

    private static string Filled(string route) =>
        string.Join('/', route.Split('/').Select(segment => segment.StartsWith('{') ? "x1" : segment));

    private WebApplicationFactory<Program> WithPhone(string value) => unset.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton(PhoneAccess.Parse(value))));

    private IEnumerable<(string Method, string Route)> MappedApiRoutes() =>
        from source in factory.Services.GetServices<EndpointDataSource>()
        from endpoint in source.Endpoints.OfType<RouteEndpoint>()
        let route = endpoint.RoutePattern.RawText ?? ""
        where route.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]
        select (method, route);
}
