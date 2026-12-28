using System.Net;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Identity;
using Admin.Host.Jobs;
using Admin.Host.Tests.Identity;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Compose;

public sealed class ComposeServiceTests : IAsyncDisposable
{
    private static readonly RepoPaths Paths = new(
        "/repo/backend",
        "/repo/frontend",
        "/repo/backend/deploy/compose/docker-compose.yml");
    private readonly FakeTimeProvider time = new();
    private readonly JobRegistry registry;
    private readonly FakeProcessRunner runner;

    public ComposeServiceTests()
    {
        registry = new JobRegistry(time);
        runner = new FakeProcessRunner(registry);
    }

    private ComposeService Service => new(runner, Paths, time);

    public ValueTask DisposeAsync() => runner.DisposeAsync();

    [Fact]
    public void Up_runs_compose_up_detached_and_waits()
    {
        Service.Up();

        ProcessSpec spec = runner.Started.Single();
        spec.FileName.ShouldBe("docker");
        spec.Arguments.ShouldBe(["compose", "-f", Paths.ComposeFile, "--progress", "json", "up", "-d", "--wait"]);
        spec.WorkingDirectory.ShouldBe("/repo/backend");
    }

    /// <summary>A reset runs both, so they cover it; one service's stop or start leaves Keycloak as it is.</summary>
    [Theory]
    [InlineData("up", true)]
    [InlineData("down", true)]
    [InlineData("down -v", true)]
    [InlineData("start", false)]
    public async Task An_up_or_a_down_drops_the_tokens_the_last_keycloak_signed(string verb, bool dropped)
    {
        string grant = $$"""{"access_token":"{{TokenServiceTests.Jwt("{}")}}","expires_in":300}""";
        ScriptedHandler keycloak = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(grant),
        });
        TokenService tokens = new(new HttpClient(keycloak), Options.Create(new AdminOptions()), time);
        await tokens.GetAsync("demo", "demo", TestContext.Current.CancellationToken);
        ComposeService service = new(runner, Paths, time, tokens: tokens);

        Job job = verb switch
        {
            "up" => service.Up(),
            "start" => service.Start("web-bff"),
            _ => service.Down(wipeVolumes: verb == "down -v"),
        };
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        TimeSpan wait = dropped ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(200);
        SpinWait.SpinUntil(() => tokens.CachedCount == 0, wait).ShouldBe(dropped);
    }

    [Fact]
    public async Task An_up_that_never_exits_is_stopped_at_its_cap_and_says_so()
    {
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} --progress json up");
        Job up = Service.Up();

        time.Advance(ComposeService.UpCap - TimeSpan.FromTicks(1));
        up.Status.State.ShouldBe(JobState.Running, "the cap is not reached a tick early");

        time.Advance(TimeSpan.FromTicks(1));
        (await up.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBe(-1);
        string stopped = "up -d --wait " + JobCap.Stopped(ComposeService.UpCap);
        up.Since(-1).ShouldContain(l => l.Text.EndsWith(stopped, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("down")]
    [InlineData("stop")]
    [InlineData("start")]
    public async Task A_down_a_stop_or_a_start_that_never_exits_is_stopped_at_the_command_cap(string verb)
    {
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} {verb}");
        Job job = verb switch
        {
            "down" => Service.Down(wipeVolumes: false),
            "stop" => Service.Stop("web-bff"),
            _ => Service.Start("web-bff"),
        };

        time.Advance(ComposeService.CommandCap);

        (await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBe(-1);
    }

    [Fact]
    public void Down_wipes_volumes_only_when_asked()
    {
        Service.Down(wipeVolumes: false);
        Service.Down(wipeVolumes: true);

        runner.Started[0].Arguments.ShouldBe(["compose", "-f", Paths.ComposeFile, "down"]);
        runner.Started[1].Arguments.ShouldBe(["compose", "-f", Paths.ComposeFile, "down", "-v"]);
    }

    [Fact]
    public void FollowLogs_tails_the_named_services()
    {
        Service.FollowLogs(["gateway", "web-bff"]);

        runner.Started.Single().Arguments.ShouldBe(
            [
                "compose",
                "-f",
                Paths.ComposeFile,
                "logs",
                "-f",
                "--tail",
                "200",
                "gateway",
                "web-bff"
            ]);
    }

    [Fact]
    public void Exec_runs_inside_the_service_without_a_tty()
    {
        Service.Exec("rabbitmq", "rabbitmqctl", "list_queues");

        runner.Started.Single().Arguments.ShouldBe(
            [
                "compose",
                "-f",
                Paths.ComposeFile,
                "exec",
                "-T",
                "rabbitmq",
                "rabbitmqctl",
                "list_queues"
            ]);
    }

    [Fact]
    public async Task Ps_parses_the_services_when_docker_answers()
    {
        runner.On(
            "docker",
            $"compose -f {Paths.ComposeFile} ps -a --format json",
            0,
            """{"Name":"commerce-gateway-1","Service":"gateway","State":"running","Health":"healthy","ExitCode":0,"Publishers":[]}""");

        ComposeStatus status = await Service.PsAsync(TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeTrue();
        status.Services.Single().Service.ShouldBe("gateway");
    }

    [Fact]
    public async Task Ps_is_unreachable_with_the_exit_code_when_docker_fails()
    {
        // No stderr is scripted: a non-zero exit with nothing on stderr reports the exit code.
        runner.On("docker", $"compose -f {Paths.ComposeFile} ps", 1);

        ComposeStatus status = await Service.PsAsync(TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeFalse();
        status.Error.ShouldBe("docker compose ps exited with 1");
        status.Services.ShouldBeEmpty();
    }

    [Fact]
    public async Task Ps_is_unreachable_when_docker_is_not_installed()
    {
        // No script: the fake exits 127 with a stderr line, the same shape as a missing executable.
        ComposeStatus status = await Service.PsAsync(TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeFalse();
        status.Error.ShouldStartWith("fake: no script for docker compose");
    }

    [Fact]
    public async Task Ps_stops_the_job_when_the_caller_cancels_before_it_answers()
    {
        // A long-running script never exits on its own, the same shape as a
        // docker compose ps that never answers because the daemon is stuck.
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} ps");
        using CancellationTokenSource cts = new();

        Task<ComposeStatus> psTask = Service.PsAsync(cts.Token);
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => psTask);
        runner.Started.Count.ShouldBe(1);
        runner.LastStarted.ShouldNotBeNull().Status.State.ShouldBe(JobState.Exited);
        registry.All().ShouldBeEmpty();
    }

    [Fact]
    public async Task Ps_stops_the_job_and_is_unreachable_when_it_does_not_answer_within_30_seconds()
    {
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} ps");

        Task<ComposeStatus> psTask = Service.PsAsync(TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(29));
        psTask.IsCompleted.ShouldBeFalse();

        time.Advance(TimeSpan.FromSeconds(1));
        ComposeStatus status = await psTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeFalse();
        status.Error.ShouldNotBeNull().ShouldContain("did not answer within 30 seconds");
        runner.Started.Count.ShouldBe(1);
        runner.LastStarted.ShouldNotBeNull().Status.State.ShouldBe(JobState.Exited);
        registry.All().ShouldBeEmpty();
    }

    [Fact]
    public async Task Ps_is_unreachable_when_the_output_cannot_be_parsed()
    {
        // A warning line on stdout ahead of the JSON rows, or truncated output,
        // is not valid JSON; the parser throws and PsAsync must not propagate it.
        runner.On(
            "docker",
            $"compose -f {Paths.ComposeFile} ps -a --format json",
            0,
            """{"Name":"commerce-gateway-1","Service":"gateway","State":"running","Health":"healthy","ExitCode":0,"Publishers":[]}""",
            "WARN[0000] something");

        ComposeStatus status = await Service.PsAsync(TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeFalse();
        status.Error.ShouldNotBeNull().ShouldContain("could not be parsed");
    }

    [Fact]
    public async Task ExecAsync_returns_the_stdout_lines_when_the_command_exits_zero()
    {
        runner.On("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq rabbitmqctl list_queues", 0, "[", "]");

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBeNull();
        output.Stdout.ShouldBe(["[", "]"]);
        runner.Started.Single().Arguments.ShouldBe(
            [
                "compose",
                "-f",
                Paths.ComposeFile,
                "exec",
                "-T",
                "rabbitmq",
                "rabbitmqctl",
                "list_queues"
            ]);
    }

    [Fact]
    public async Task ExecAsync_fails_with_the_exit_code_when_the_command_wrote_no_stderr()
    {
        runner.On("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq", 1);

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe("docker compose exec rabbitmq exited with 1");
        output.Stdout.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecAsync_fails_with_the_stderr_line_when_the_command_cannot_start()
    {
        // No script: the fake exits 127 with a stderr line, the shape of a service that is not running.
        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldNotBeNull().ShouldStartWith("fake: no script for docker compose");
    }

    [Fact]
    public async Task ExecAsync_stops_the_job_and_fails_when_it_does_not_answer_within_30_seconds()
    {
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq");

        Task<CommandOutput> execTask = Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(30));
        CommandOutput output = await execTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        output.Error.ShouldBe("docker compose exec rabbitmq did not answer within 30 seconds");
        runner.Started.Count.ShouldBe(1);
        runner.LastStarted.ShouldNotBeNull().Status.State.ShouldBe(JobState.Exited);
        registry.All().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecAsync_stops_the_job_when_the_caller_cancels()
    {
        runner.OnLongRunning("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq");
        using CancellationTokenSource cts = new();

        Task<CommandOutput> execTask = Service.ExecAsync("rabbitmq", ["rabbitmqctl", "list_queues"], cts.Token);
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => execTask);
        runner.Started.Count.ShouldBe(1);
        runner.LastStarted.ShouldNotBeNull().Status.State.ShouldBe(JobState.Exited);
        registry.All().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecAsync_fails_with_the_first_stderr_line_that_starts_with_Error_when_one_is_present()
    {
        runner.OnFailing(
            "docker",
            $"compose -f {Paths.ComposeFile} exec -T rabbitmq",
            64,
            "Error: this command requires the 'rabbit' app to be running on the target node. Start it with 'rabbitmqctl start_app'.",
            "Arguments given:",
            "\tlist_queues name messages --formatter json",
            "",
            "Usage",
            "",
            "rabbitmqctl [--node <node>] [--longnames] [--quiet] list_queues [--vhost <vhost>] ... [--timeout <timeout>]",
            "Error: a later error line is not the cause the first one names");

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues", "name", "messages", "--formatter", "json"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe("Error: this command requires the 'rabbit' app to be running on the target node. Start it with 'rabbitmqctl start_app'.");
    }

    [Fact]
    public async Task ExecAsync_fails_with_the_last_non_blank_stderr_line_when_none_starts_with_Error()
    {
        runner.OnFailing(
            "docker",
            $"compose -f {Paths.ComposeFile} exec -T rabbitmq",
            1,
            "a banner",
            "some detail",
            "something failed",
            "");

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe("something failed");
    }

    [Fact]
    public async Task ExecAsync_fails_with_the_exit_code_when_every_stderr_line_is_blank()
    {
        runner.OnFailing("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq", 1, "", "  ");

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe("docker compose exec rabbitmq exited with 1");
    }

    [Fact]
    public async Task ExecAsync_fails_when_a_successful_command_printed_more_lines_than_the_jobs_ring_holds()
    {
        // The ring keeps only the last 2000 lines: a listing this long loses its
        // opening line before CompleteAsync ever reads it back.
        string[] lines = [.. Enumerable.Range(0, 2001).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        runner.On("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq", 0, lines);

        CommandOutput output = await Service.ExecAsync(
            "rabbitmq",
            ["rabbitmqctl", "list_queues"],
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe("docker compose exec rabbitmq printed more than 2000 lines; only the last 2000 were kept");
        output.Stdout.ShouldBeEmpty();
    }

    [Fact]
    public async Task However_many_ps_and_exec_reads_run_an_exited_job_stays_findable()
    {
        runner.On("docker", $"compose -f {Paths.ComposeFile} ps -a --format json", 0)
            .On("docker", $"compose -f {Paths.ComposeFile} exec -T rabbitmq", 0, "[", "]");
        Job down = Service.Down(wipeVolumes: false);

        for (int i = 0; i < JobRegistry.KeepExited + 1; i++)
        {
            time.Advance(TimeSpan.FromSeconds(3));
            await Service.PsAsync(TestContext.Current.CancellationToken);
            await Service.ExecAsync("rabbitmq", ["rabbitmqctl", "list_queues"], TestContext.Current.CancellationToken);
        }

        registry.All().ShouldHaveSingleItem().ShouldBeSameAs(down);
    }
}
