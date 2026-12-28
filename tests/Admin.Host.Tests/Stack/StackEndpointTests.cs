using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Host.Compose;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Admin.Host.Tests.Stack;

public sealed class StackEndpointTests : IClassFixture<AdminHostFactory>
{
    private static readonly string[] GatewayOnly = ["gateway"];

    private readonly AdminHostFactory factory;
    private readonly HttpClient client;

    public StackEndpointTests(AdminHostFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
    }

    private FakeProcessRunner Runner => factory.Services.GetRequiredService<FakeProcessRunner>();

    private int StressSpecs => Runner.Started.Count(s => s.Arguments.Contains(Admin.Host.Stack.StressRunService.Up));

    [Fact]
    public async Task Stack_reports_compose_services_and_reachability()
    {
        JsonElement stack = await client.GetFromJsonAsync<JsonElement>(
            "/api/stack",
            TestContext.Current.CancellationToken);

        stack.GetProperty("backend").GetProperty("reachable").GetBoolean().ShouldBeTrue();
        stack.GetProperty("backend").GetProperty("services").EnumerateArray()
            .Select(s => s.GetProperty("service").GetString()).ShouldContain("gateway");
        stack.GetProperty("reachability").EnumerateArray().Count().ShouldBe(14);
    }

    [Fact]
    public async Task Up_starts_a_compose_up_job()
    {
        HttpResponseMessage response = await client.PostAsync(
            "/api/stack/backend/up",
            null,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonElement job = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        job.GetProperty("commandLine").GetString().ShouldEndWith("up -d --wait");
        Runner.Started.ShouldContain(s => s.Arguments.Contains("up"));
    }

    [Fact]
    public async Task Down_without_wipe_needs_no_confirmation()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/stack/backend/down",
            new { wipeVolumes = false },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        Runner.Started[^1].Arguments.ShouldNotContain("-v");
    }

    [Theory]
    [InlineData("extreme", "knee")]
    [InlineData("low", "never")]
    public async Task
        A_stress_run_asked_for_a_level_or_rule_the_backend_does_not_name_is_refused_before_anything_starts(
            string level,
            string stop)
    {
        int stressSpecsBefore = Runner.Started.Count(s => s.Arguments.Contains(Admin.Host.Stack.StressRunService.Up));

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/stack/stress-run",
            new { level, stop },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("title").GetString().ShouldBe("Stress run refused");
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("not one the backend names");
        Runner.Started.Count(s => s.Arguments.Contains(Admin.Host.Stack.StressRunService.Up)).ShouldBe(stressSpecsBefore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stress_run_with_a_body_that_is_not_json_is_refused_rather_than_run_at_the_defaults(bool chunked)
    {
        int stressSpecsBefore = Runner.Started.Count(s => s.Arguments.Contains(Admin.Host.Stack.StressRunService.Up));
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/stress-run")
        {
            Content = new StringContent(
                "level=high",
                System.Text.Encoding.UTF8,
                "text/plain")
        };
        request.Headers.TransferEncodingChunked = chunked;

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        Runner.Started.Count(s => s.Arguments.Contains(Admin.Host.Stack.StressRunService.Up)).ShouldBe(stressSpecsBefore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stress_run_with_a_body_that_names_no_type_is_refused_rather_than_run(bool sized)
    {
        int stressSpecsBefore = StressSpecs;
        string text = "{\"level\":\"high\"}";
        using HttpContent content = sized ? new StringContent(text) : new UnsizedContent(text);
        content.Headers.ContentType = null;
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/stack/stress-run") { Content = content };
        request.Headers.TransferEncodingChunked = !sized;

        // With no length sent, it is the one-byte read that finds the body.
        content.Headers.ContentLength.ShouldBe(sized ? (long?)text.Length : null);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        StressSpecs.ShouldBe(stressSpecsBefore);
    }

    [Theory]
    [InlineData("{\"profile\":\"xhigh\"}")]
    [InlineData("{\"level\":\"high\",\"lvl\":\"low\"}")]
    [InlineData("null")]
    public async Task A_stress_run_with_a_json_body_that_names_neither_key_is_refused_rather_than_run(string body)
    {
        int stressSpecsBefore = StressSpecs;
        using StringContent content = new(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PostAsync(
            "/api/stack/stress-run",
            content,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
        problem.GetProperty("title").GetString().ShouldBe("Stress run refused");
        StressSpecs.ShouldBe(stressSpecsBefore);
    }

    [Fact]
    public async Task Wiping_volumes_without_the_typed_confirmation_is_refused()
    {
        // R5: FakeProcessRunner is shared across the fixture, and xunit v3 does
        // not guarantee method order, so the sibling test below can already have
        // recorded a "-v" spec. Assert this request adds none, rather than that
        // none exists.
        int wipeSpecsBefore = Runner.Started.Count(s => s.Arguments.Contains("-v"));

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/stack/backend/down",
            new { wipeVolumes = true, confirm = "yes" },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("title").GetString().ShouldBe("Confirmation required");
        Runner.Started.Count(s => s.Arguments.Contains("-v")).ShouldBe(wipeSpecsBefore);
    }

    [Fact]
    public async Task Wiping_volumes_with_the_typed_confirmation_runs_down_v()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/stack/backend/down",
            new { wipeVolumes = true, confirm = "down -v" },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        Runner.Started[^1].Arguments.TakeLast(2).ShouldBe(["down", "-v"]);
    }

    [Fact]
    public async Task Up_while_a_projection_rebuild_runs_is_refused_naming_the_rebuild_and_starts_nothing()
    {
        Job rebuild = factory.Services.GetRequiredService<JobRegistry>().Create(new ProcessSpec(
            "bff-replay",
            ["--reset"],
            "/repo/backend"));
        factory.Services.GetRequiredService<ComposeGate>().Claim("rebuild", () => rebuild);
        int upsBefore = Runner.Started.Count(s => s.Arguments.Contains("up"));

        try
        {
            HttpResponseMessage response = await client.PostAsync(
                "/api/stack/backend/up",
                null,
                TestContext.Current.CancellationToken);

            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            problem.GetProperty("detail").GetString().ShouldStartWith($"A rebuild (job {rebuild.Id}) is still running, so this up was not started.");
            Runner.Started.Count(s => s.Arguments.Contains("up")).ShouldBe(upsBefore);
        }
        finally
        {
            // The gate is the fixture's singleton: the sibling tests' Up and Down must find it free.
            rebuild.MarkExited(0);
        }
    }

    [Fact]
    public async Task Follow_logs_starts_a_running_job_for_the_named_services()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonElement job = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        job.GetProperty("state").GetString().ShouldBe("Running");
        job.GetProperty("commandLine").GetString().ShouldEndWith("logs -f --tail 200 gateway");
    }

    [Theory]
    [InlineData("--since=1s")]
    [InlineData("-t")]
    [InlineData("gateway;ls")]
    [InlineData("")]
    [InlineData("gateway\n")]
    [InlineData(null)]
    public async Task Follow_logs_refuses_a_name_that_is_not_a_compose_service_name_and_starts_no_job(string? name)
    {
        int followsBefore = Runner.Started.Count(s => s.Arguments.Contains("logs"));

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = new[] { "gateway", name } },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("title").GetString().ShouldBe("Not a service name");
        Runner.Started.Count(s => s.Arguments.Contains("logs")).ShouldBe(followsBefore);
    }

    [Fact]
    public async Task A_second_follow_stops_the_first_so_only_one_logs_process_runs()
    {
        HttpResponseMessage first = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);
        string firstId = (await first.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;

        HttpResponseMessage second = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);
        JsonElement secondJob = await second.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        secondJob.GetProperty("state").GetString().ShouldBe("Running");
        JsonElement firstNow = await client.GetFromJsonAsync<JsonElement>(
            $"/api/jobs/{firstId}",
            TestContext.Current.CancellationToken);
        firstNow.GetProperty("summary").GetProperty("state").GetString().ShouldBe("Exited");
        JsonElement secondNow = await client.GetFromJsonAsync<JsonElement>(
            $"/api/jobs/{secondJob.GetProperty("id").GetString()}",
            TestContext.Current.CancellationToken);
        secondNow.GetProperty("summary").GetProperty("state").GetString().ShouldBe("Running");
    }

    [Fact]
    public async Task Stopping_the_follow_ends_its_job()
    {
        HttpResponseMessage started = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);
        string id = (await started.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;

        HttpResponseMessage stopped = await client.PostAsync(
            $"/api/logs/follow/{id}/stop",
            null,
            TestContext.Current.CancellationToken);

        stopped.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        JsonElement job = await client.GetFromJsonAsync<JsonElement>(
            $"/api/jobs/{id}",
            TestContext.Current.CancellationToken);
        job.GetProperty("summary").GetProperty("state").GetString().ShouldBe("Exited");
    }

    [Fact]
    public async Task A_stop_that_reaches_the_host_after_the_next_follow_ends_nothing()
    {
        HttpResponseMessage first = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);
        string firstId = (await first.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;
        HttpResponseMessage second = await client.PostAsJsonAsync(
            "/api/logs/follow",
            new { services = GatewayOnly },
            TestContext.Current.CancellationToken);
        string secondId = (await second.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;

        HttpResponseMessage stopped = await client.PostAsync(
            $"/api/logs/follow/{firstId}/stop",
            null,
            TestContext.Current.CancellationToken);

        stopped.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        JsonElement secondNow = await client.GetFromJsonAsync<JsonElement>(
            $"/api/jobs/{secondId}",
            TestContext.Current.CancellationToken);
        secondNow.GetProperty("summary").GetProperty("state").GetString().ShouldBe("Running");
    }

    /// <summary>A body whose length is not worked out first, so the request goes with no Content-Length.</summary>
    private sealed class UnsizedContent(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }
    }
}
