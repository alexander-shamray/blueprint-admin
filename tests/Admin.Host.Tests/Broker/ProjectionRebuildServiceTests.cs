using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Host.Broker;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Admin.Host.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Broker;

public sealed class ProjectionRebuildServiceTests : IAsyncDisposable
{
    private static readonly RepoPaths Paths = new(
        "/repo/backend",
        "/repo/frontend",
        "/repo/backend/deploy/compose/docker-compose.yml");
    private static readonly string Prefix = $"compose -f {Paths.ComposeFile} ";
    private static readonly string ListQueues = Prefix + "exec -T rabbitmq rabbitmqctl list_queues name messages --formatter json";
    private const string Tool = "run --project tools/bff-replay";

    private readonly FakeTimeProvider time = new();
    private readonly ComposeGate gate = new();
    private readonly JobRegistry registry;
    private readonly FakeProcessRunner runner;
    private readonly RebuildJournal journal = TemporaryJournal();

    public ProjectionRebuildServiceTests()
    {
        registry = new JobRegistry(time);
        runner = new FakeProcessRunner(registry);
    }

    public async ValueTask DisposeAsync()
    {
        await runner.DisposeAsync();
        journal.TryDelete();
    }

    [Fact]
    public async Task A_repair_runs_the_tool_alone_in_the_backend_clone_with_its_connections_then_watches_the_queue()
    {
        runner.On("dotnet", Tool, 0, "Sent 0 event(s) to bff-order-events.").On("docker", ListQueues, 0, Queues(0));

        Job job = Service().Start(RebuildMode.Repair).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(0);
        Texts(job).ShouldBe(
        [
            "$ dotnet run --project tools/bff-replay",
            "Sent 0 event(s) to bff-order-events.",
            Drained,
        ]);

        ProcessSpec spec = runner.Started.Single(s => s.FileName == "dotnet");
        spec.WorkingDirectory.ShouldBe(Paths.BackendDir);
        spec.Environment!.Keys.ShouldBe(
        [
            "ConnectionStrings__Bff",
            "ConnectionStrings__RabbitMq",
            "ConnectionStrings__CatalogOutbox",
            "ConnectionStrings__OrderingOutbox",
            "ConnectionStrings__PaymentsOutbox",
            "ConnectionStrings__ShippingOutbox",
            "ConnectionStrings__ReceiptsOutbox",
        ]);
        runner.Started.Any(s => s.Arguments.Contains("stop")).ShouldBeFalse("a repair leaves the BFF running");
    }

    [Theory]
    [InlineData("semi;colon")]
    [InlineData("'quoted\"")]
    [InlineData(" spaced ")]
    public void A_password_the_connection_string_quotes_reaches_it_whole_and_is_a_secret_either_way(string password)
    {
        AdminOptions options = new() { SqlPassword = password };
        string connection = BffReplayConnections.For(options)["ConnectionStrings__Bff"];

        new DbConnectionStringBuilder { ConnectionString = connection }["Password"].ShouldBe(password);
        BffReplayConnections.Secrets(options).ShouldContain(password);
        BffReplayConnections.Secrets(options).ShouldContain(s =>
            s != password && s.Length > 0 && connection.Contains($"Password={s};"));
    }

    [Fact]
    public void The_fake_tool_reports_every_publisher_it_is_handed()
    {
        foreach (string publisher in BffReplayConnections.Publishers)
        {
            ReplayRecordings.Repair.ShouldContain($"{publisher}: ", Case.Sensitive);
            ReplayRecordings.Rebuild.ShouldContain($"{publisher}: ", Case.Sensitive);
        }
    }

    [Fact]
    public async Task A_rebuild_stops_the_bff_then_runs_the_tool_with_reset_then_starts_the_bff_then_watches_the_queue()
    {
        runner.On("docker", Prefix + "stop web-bff", 0, "Stopped")
            .On("dotnet", Tool + " -- --reset", 0, "Reset: deleted")
            .On("docker", Prefix + "start web-bff", 0, "Started")
            .On("docker", ListQueues, 0, Queues(0));

        Job job = Service().Start(RebuildMode.Rebuild).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(0);
        Texts(job).ShouldBe(
        [
            $"$ docker {Prefix}stop web-bff",
            "Stopped",
            "$ dotnet run --project tools/bff-replay -- --reset",
            "Reset: deleted",
            $"$ docker {Prefix}start web-bff",
            "Started",
            Drained,
        ]);
        journal.Exists.ShouldBeFalse("the start has run, so the journal is gone");
    }

    [Fact]
    public async Task A_bff_that_will_not_stop_ends_the_rebuild_before_the_tool_deletes_anything()
    {
        runner.OnFailing("docker", Prefix + "stop web-bff", 1, "no such service").On(
            "dotnet",
            Tool + " -- --reset",
            0,
            "Reset: deleted");

        Job job = Service().Start(RebuildMode.Rebuild).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(1);
        runner.Started.Select(s => s.FileName).ShouldBe(["docker"]);
        journal.Exists.ShouldBeTrue("a stop that did not finish may still have stopped the BFF");
    }

    [Fact]
    public async Task A_tool_that_fails_still_has_the_bff_started_again_and_the_run_exits_non_zero_without_watching()
    {
        runner.On("docker", Prefix + "stop web-bff", 0)
            .OnFailing("dotnet", Tool + " -- --reset", 3, "SqlException")
            .On("docker", Prefix + "start web-bff", 0, "Started")
            .On("docker", ListQueues, 0, Queues(0));

        Job job = Service().Start(RebuildMode.Rebuild).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(1);
        runner.Started.Select(s => s.Arguments[^1]).ShouldBe(["web-bff", "--reset", "web-bff"]);
        Texts(job).ShouldContain("The tool did not finish; the BFF is started again and the projection may be partial. Read the tool's lines above before another run.");
        Texts(job).ShouldNotContain(t => t.Contains("drained", StringComparison.Ordinal));
        runner.Started.Any(s => s.Arguments.Contains("rabbitmqctl")).ShouldBeFalse("a failed run does not watch the queue");
    }

    [Fact]
    public async Task A_tool_that_never_exits_is_stopped_at_its_cap_so_the_bff_is_started_again_and_the_gate_freed()
    {
        runner.On("docker", Prefix + "stop web-bff", 0)
            .OnLongRunning("dotnet", Tool + " -- --reset")
            .On("docker", Prefix + "start web-bff", 0, "Started");

        Job job = Service().Start(RebuildMode.Rebuild).Job;

        // The tool starts on the run's own thread, so its cap is armed at a moment the test cannot see: each poll moves
        // the clock a cap on, and the first one after the arming reaches it. No other timer runs before the run ends.
        await WaitUntilAsync(() =>
        {
            time.Advance(ProjectionRebuildService.ReplayCap);

            return job.Completion.IsCompleted;
        });

        (await job.Completion).ShouldBe(1);
        runner.Started.Select(s => s.Arguments[^1]).ShouldBe(["web-bff", "--reset", "web-bff"]);
        string stopped = JobCap.Stopped(ProjectionRebuildService.ReplayCap);
        Texts(job).ShouldContain(t => t.EndsWith(stopped, StringComparison.Ordinal));
        string restarted = "The tool did not finish; the BFF is started again";
        Texts(job).ShouldContain(t => t.StartsWith(restarted, StringComparison.Ordinal));
        Job reset = registry.Create(new ProcessSpec("reset", [], Paths.BackendDir));
        gate.Claim("reset", () => reset).Kind.ShouldBe("reset");
    }

    [Fact]
    public async Task A_queue_still_holding_messages_at_the_cap_is_said_so_and_the_run_still_exits_zero()
    {
        runner.On("dotnet", Tool, 0, "Sent 24 event(s) to bff-order-events.").On("docker", ListQueues, 0, Queues(5));

        Job job = Service().Start(RebuildMode.Repair).Job;
        int waits = 0;

        while (true)
        {
            await WaitUntilAsync(() => job.Status.State == JobState.Exited || Waits(job) > waits);

            if (job.Status.State == JobState.Exited)
            {
                break;
            }

            waits = Waits(job);
            time.Advance(ProjectionRebuildService.DrainInterval);
        }

        job.Status.ExitCode.ShouldBe(0);
        Texts(job)[^1].ShouldBe(
            $"bff-order-events: 5 message(s) still waiting after {ProjectionRebuildService.DrainCap.TotalSeconds:0} s; "
            + "watch the Broker screen and trust the projection once "
            + "bff-order-events, bff-packing-events, bff-amendment-events, bff-receipt-events are all empty.");
        Waits(job).ShouldBe((int)(ProjectionRebuildService.DrainCap / ProjectionRebuildService.DrainInterval));
    }

    [Fact]
    public async Task A_broker_that_does_not_answer_is_said_so_and_does_not_fail_a_run_that_succeeded()
    {
        runner.On("dotnet", Tool, 0, "Sent 0 event(s) to bff-order-events.").OnFailing(
            "docker",
            ListQueues,
            1,
            "service rabbitmq is not running");

        Job job = Service().Start(RebuildMode.Repair).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(0);
        Texts(job)[^1].ShouldStartWith($"{Watched}: the broker did not answer (");
    }

    [Fact]
    public async Task A_queue_the_broker_does_not_declare_is_said_so()
    {
        runner.On("dotnet", Tool, 0).On(
            "docker",
            ListQueues,
            0,
            "[",
            """{"name":"ordering-commands","messages":0}""",
            "]");

        Job job = Service().Start(RebuildMode.Repair).Job;
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Texts(job)[^1].ShouldBe($"{Watched}: queue not declared; watch the Broker screen.");
    }

    [Fact]
    public async Task A_packing_or_amendment_queue_still_holding_keeps_the_watch_going_though_the_order_queue_is_empty()
    {
        runner.On("dotnet", Tool, 0).On("docker", ListQueues, 0, Queues(0, packingDepth: 3, amendmentDepth: 2));

        Job job = Service().Start(RebuildMode.Repair).Job;
        await WaitUntilAsync(() => Waits(job) > 0);

        Texts(job)[^1].ShouldBe("bff-packing-events: 3 message(s), bff-amendment-events: 2 message(s) waiting");
        Texts(job).ShouldNotContain(Drained);
    }

    [Fact]
    public async Task One_undeclared_queue_among_the_four_is_named_and_nothing_is_said_to_be_drained()
    {
        runner.On("dotnet", Tool, 0).On(
            "docker",
            ListQueues,
            0,
            "[",
            """{"name":"bff-order-events","messages":0}""",
            """,{"name":"bff-packing-events","messages":0}""",
            """,{"name":"bff-receipt-events","messages":0}""",
            "]");

        Job job = Service().Start(RebuildMode.Repair).Job;
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Texts(job)[^1].ShouldBe("bff-amendment-events: queue not declared; watch the Broker screen.");
        Texts(job).ShouldNotContain(Drained);
    }

    [Fact]
    public void A_second_run_of_the_same_kind_while_one_is_going_returns_the_running_one()
    {
        runner.OnLongRunning("dotnet", Tool);
        ProjectionRebuildService service = Service();

        Claim first = service.Start(RebuildMode.Repair);
        Claim second = service.Start(RebuildMode.Repair);

        second.Job.ShouldBeSameAs(first.Job);
        second.Kind.ShouldBe("repair");
    }

    [Fact]
    public void A_run_of_the_other_kind_while_one_is_going_reports_the_kind_that_is_running_and_starts_nothing()
    {
        runner.OnLongRunning("dotnet", Tool);
        ProjectionRebuildService service = Service();

        Claim repair = service.Start(RebuildMode.Repair);
        Claim asked = service.Start(RebuildMode.Rebuild);

        asked.Job.ShouldBeSameAs(repair.Job);
        asked.Kind.ShouldBe("repair");
        runner.Started.Any(s => s.Arguments.Contains("stop")).ShouldBeFalse("the refused rebuild must not stop the BFF");
    }

    [Fact]
    public void A_rebuild_while_a_reset_holds_the_compose_gate_returns_the_reset_and_stops_nothing()
    {
        Job reset = registry.Create(new ProcessSpec("reset", ["down -v", "up -d --wait", "readiness"], Paths.BackendDir));
        gate.Claim("reset", () => reset);

        Claim asked = Service().Start(RebuildMode.Rebuild);

        asked.Job.ShouldBeSameAs(reset);
        asked.Kind.ShouldBe("reset");
        runner.Started.ShouldBeEmpty("the refused rebuild must not stop the BFF");
    }

    [Fact]
    public void A_repair_touches_no_service_so_a_running_reset_does_not_hold_it_back()
    {
        runner.OnLongRunning("dotnet", Tool);
        gate.Claim("reset", () => registry.Create(new ProcessSpec("reset", [], Paths.BackendDir)));

        Claim repair = Service().Start(RebuildMode.Repair);

        repair.Kind.ShouldBe("repair");
    }

    [Fact]
    public void A_running_rebuild_holds_the_compose_gate_against_a_reset()
    {
        runner.On("docker", Prefix + "stop web-bff", 0).OnLongRunning("dotnet", Tool);
        Claim rebuild = Service().Start(RebuildMode.Rebuild);

        gate.Claim("reset", () => throw new InvalidOperationException("the reset must not start")).ShouldBeSameAs(rebuild);
    }

    [Fact]
    public async Task A_run_after_the_last_one_ended_starts_a_new_job_of_whatever_kind()
    {
        runner.On("dotnet", Tool + " -- --reset", 0).On("dotnet", Tool, 0).On("docker", ListQueues, 0, Queues(0))
            .On("docker", Prefix + "stop web-bff", 0).On("docker", Prefix + "start web-bff", 0);
        ProjectionRebuildService service = Service();

        Claim first = service.Start(RebuildMode.Repair);
        await first.Job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Claim second = service.Start(RebuildMode.Rebuild);

        second.Job.ShouldNotBeSameAs(first.Job);
        second.Kind.ShouldBe("rebuild");
        await second.Job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        runner.Started.Select(s => s.Arguments[^1]).ShouldContain(
            "--reset",
            "the rebuild must run the tool with --reset");
    }

    [Fact]
    public async Task A_runner_that_throws_for_the_tool_still_has_the_bff_started_again()
    {
        runner.On("docker", Prefix + "stop web-bff", 0).On("docker", Prefix + "start web-bff", 0, "Started");
        ThrowingRunner throwing = new(runner, "dotnet");
        ComposeService compose = new(throwing, Paths, time);
        ProjectionRebuildService service = new(
            compose,
            gate,
            throwing,
            new BrokerService(compose, Options.Create(new AdminOptions())),
            registry,
            Paths,
            journal,
            Options.Create(new AdminOptions()),
            time);

        Job job = service.Start(RebuildMode.Rebuild).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(1);
        runner.Started.Select(s => s.Arguments[^1]).ShouldBe(["web-bff", "web-bff"]);
        List<string> texts = Texts(job);
        texts.ShouldContain("Started");

        // The tool's marker comes before its failure, so the step strip fails bff-replay rather than the stop.
        int at = texts.IndexOf("$ dotnet run --project tools/bff-replay -- --reset");
        at.ShouldBeGreaterThan(texts.FindIndex(t => t.EndsWith("stop web-bff", StringComparison.Ordinal)));
        texts.GetRange(at + 1, 2).ShouldBe(
        [
            "The tool could not run: boom",
            "dotnet run --project tools/bff-replay -- --reset exited with -1.",
        ]);
    }

    [Fact]
    public async Task A_runner_that_throws_for_a_repairs_tool_fails_the_tools_step_after_its_marker()
    {
        ThrowingRunner throwing = new(runner, "dotnet");
        ComposeService compose = new(throwing, Paths, time);
        IOptions<AdminOptions> options = Options.Create(new AdminOptions());
        ProjectionRebuildService service = new(
            compose,
            gate,
            throwing,
            new BrokerService(compose, options),
            registry,
            Paths,
            journal,
            options,
            time);

        Job job = service.Start(RebuildMode.Repair).Job;
        int exit = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        exit.ShouldBe(1);
        Texts(job).ShouldBe(
        [
            "$ dotnet run --project tools/bff-replay",
            "The tool could not run: boom",
            "dotnet run --project tools/bff-replay exited with -1.",
        ]);
    }

    /// <summary>Throws from <c>Start</c> for one executable, as a process that cannot be started for a reason the runner does not catch.</summary>
    private sealed class ThrowingRunner(IProcessRunner inner, string fileName) : IProcessRunner
    {
        public Job Start(ProcessSpec spec) => spec.FileName == fileName ? throw new InvalidOperationException("boom") : inner.Start(spec);

        public Task StopAsync(Job job, CancellationToken cancellationToken) => inner.StopAsync(job, cancellationToken);
    }

    [Fact]
    public void The_plan_states_every_limit_and_the_typed_confirmation()
    {
        ProjectionPlan plan = ProjectionRebuildService.Plan();

        plan.Queues.ShouldBe(["bff-order-events", "bff-packing-events", "bff-amendment-events", "bff-receipt-events"]);
        plan.RebuildConfirm.ShouldBe("bff-replay --reset");
        plan.Limits.Count.ShouldBe(ProjectionRebuildService.Limits.Length);
        plan.Limits.ShouldAllBe(l => l.Length > 0);
    }

    [Fact]
    public async Task A_host_that_ends_during_the_tool_leaves_the_journal_and_the_next_host_starts_the_bff()
    {
        runner.On("docker", Prefix + "stop web-bff", 0, "Stopped").OnLongRunning("dotnet", Tool + " -- --reset");

        Service().Start(RebuildMode.Rebuild);
        await WaitUntilAsync(() => runner.Started.Any(s => s.FileName == "dotnet"));

        // The host ends here: nothing of it runs on. The next one shares only the journal's directory.
        journal.Exists.ShouldBeTrue();
        JobRegistry nextRegistry = new(time);
        await using FakeProcessRunner nextRunner = new(nextRegistry);
        nextRunner.On("docker", Prefix + "start web-bff", 0, "Started");

        Claim claim = Service(nextRunner, nextRegistry, new ComposeGate()).Reconcile().ShouldNotBeNull();

        claim.Kind.ShouldBe(ProjectionRebuildService.RestartKind);
        (await claim.Job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Token)).ShouldBe(0);
        nextRunner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldBe([Prefix + "start web-bff"]);
        claim.Job.Spec.CommandLine.ShouldBe("start web-bff");
        Texts(claim.Job)[0].ShouldStartWith($"A projection rebuild's journal is still at {journal.Path}");
        Texts(claim.Job).ShouldContain("Started");
        nextRegistry.All().ShouldContain(claim.Job);
        journal.Exists.ShouldBeFalse();
    }

    [Fact]
    public void A_start_with_no_journal_starts_nothing()
    {
        Service().Reconcile().ShouldBeNull();

        runner.Started.ShouldBeEmpty();
    }

    [Fact]
    public void A_journal_the_gate_will_not_let_the_start_act_on_yet_is_kept_and_the_claim_holding_it_returned()
    {
        journal.Write(time.GetUtcNow());
        Job busy = gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Job;

        Claim refused = Service().Reconcile().ShouldNotBeNull();

        refused.Job.ShouldBeSameAs(busy);
        runner.Started.ShouldBeEmpty();
        journal.Exists.ShouldBeTrue();
    }

    [Fact]
    public async Task A_start_that_fails_still_drops_the_journal_and_says_an_up_starts_the_bff()
    {
        journal.Write(time.GetUtcNow());
        runner.OnFailing("docker", Prefix + "start web-bff", 1, "service \"web-bff\" has no container to start");

        Claim claim = Service().Reconcile().ShouldNotBeNull();

        (await claim.Job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Token)).ShouldBe(1);
        Texts(claim.Job).ShouldContain("web-bff may still be stopped; an Up starts it.");
        journal.Exists.ShouldBeFalse();
    }

    [Fact]
    public async Task The_reconciler_tries_again_once_the_gate_is_free()
    {
        journal.Write(time.GetUtcNow());
        runner.On("docker", Prefix + "start web-bff", 0, "Started");
        Job busy = gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Job;
        FirstLog log = new();
        using RebuildReconciler reconciler = new(Service(), time, log);

        await reconciler.StartAsync(TestContext.Current.CancellationToken);
        await log.Logged.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        runner.Started.ShouldBeEmpty("the gate was held, so the first try started nothing");
        busy.MarkExited(0);

        // The retry's wait is armed on the reconciler's own thread at a moment the test cannot see: each poll moves
        // the clock a wait on, and the first one after the arming reaches it.
        await WaitUntilAsync(() =>
        {
            time.Advance(RebuildReconciler.RetryAfter);

            return reconciler.ExecuteTask!.IsCompleted;
        });

        await WaitUntilAsync(() => !journal.Exists);
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldBe([Prefix + "start web-bff"]);
    }

    /// <summary>A logger that says when its first line is written: the first try, met by a held gate.</summary>
    private sealed class FirstLog : ILogger<RebuildReconciler>
    {
        public TaskCompletionSource Logged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Logged.TrySetResult();
    }

    private ProjectionRebuildService Service() => Service(runner, registry, gate);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static RebuildJournal TemporaryJournal() =>
        new(Path.Combine(Path.GetTempPath(), "blueprint-admin-tests", $"bff-rebuild-{Guid.NewGuid():N}.journal"));

    private ProjectionRebuildService Service(FakeProcessRunner processes, JobRegistry jobs, ComposeGate claims) => new(
        new ComposeService(processes, Paths, time),
        claims,
        processes,
        new BrokerService(new ComposeService(processes, Paths, time), Options.Create(new AdminOptions())),
        jobs,
        Paths,
        journal,
        Options.Create(new AdminOptions()),
        time);

    private static string[] Queues(long orderDepth, long packingDepth = 0, long amendmentDepth = 0) =>
    [
        "[",
        $$"""{"name":"bff-order-events","messages":{{orderDepth}}}""",
        $$""",{"name":"bff-packing-events","messages":{{packingDepth}}}""",
        $$""",{"name":"bff-amendment-events","messages":{{amendmentDepth}}}""",
        """,{"name":"bff-receipt-events","messages":0}""",
        """,{"name":"ordering-catalog-events","messages":0}""",
        "]",
    ];

    private const string Watched = "bff-order-events, bff-packing-events, bff-amendment-events, bff-receipt-events";

    internal const string Drained = $"{Watched}: 0 messages (drained). Trust the projection now.";

    private static int Waits(Job job) => Texts(job).Count(t => t.EndsWith(
        "message(s) waiting",
        StringComparison.Ordinal));

    private static List<string> Texts(Job job) => [.. job.Since(-1).Select(l => l.Text)];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(10);

        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, "the run never reached the awaited state");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}

public sealed class ProjectionRebuildAnswerTests
{
    private static readonly Job Running = new(
        "job-9",
        new ProcessSpec("bff-replay", [], "/repo/backend"),
        TimeProvider.System);

    [Fact]
    public void A_run_of_the_kind_asked_for_is_accepted_whether_it_was_just_started_or_already_going()
    {
        IResult result = new Claim(Running, "rebuild").Answer("rebuild").Result;

        result.ShouldBeOfType<Accepted<JobSummary>>().Value!.Id.ShouldBe("job-9");
    }

    [Theory]
    [InlineData("repair", "rebuild", "A repair (job job-9) is still running, so this rebuild was not started.")]
    [InlineData("rebuild", "repair", "A rebuild (job job-9) is still running, so this repair was not started.")]
    [InlineData("reset", "rebuild", "A reset (job job-9) is still running, so this rebuild was not started.")]
    [InlineData("rebuild", "down -v", "A rebuild (job job-9) is still running, so this down -v was not started.")]
    public void A_run_of_the_other_kind_is_refused_with_a_conflict_naming_the_one_going(
        string going,
        string wanted,
        string detail)
    {
        IResult result = new Claim(Running, going).Answer(wanted).Result;

        ProblemHttpResult problem = result.ShouldBeOfType<ProblemHttpResult>();
        problem.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        problem.ProblemDetails.Detail.ShouldStartWith(detail);
    }
}

public sealed class ProjectionRebuildEndpointTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>
{
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task The_plan_lists_the_limits_before_anything_runs()
    {
        JsonElement plan = await client.GetFromJsonAsync<JsonElement>(
            "/api/broker/projection",
            TestContext.Current.CancellationToken);

        plan.GetProperty("queues").EnumerateArray().Select(q => q.GetString()).ShouldBe(PlatformQueues.BffProjections);
        plan.GetProperty("rebuildConfirm").GetString().ShouldBe("bff-replay --reset");
        plan.GetProperty("limits").EnumerateArray().Select(l => l.GetString()).ShouldBe(ProjectionRebuildService.Limits.Select(l => l.Text));
    }

    [Fact]
    public async Task A_repair_needs_no_confirmation_and_replays_the_recorded_run()
    {
        HttpResponseMessage response = await client.PostAsync(
            "/api/broker/projection/repair",
            null,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonElement job = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        job.GetProperty("commandLine").GetString().ShouldBe("bff-replay");

        string output = await FinishedOutputAsync(job.GetProperty("id").GetString()!);

        output.ShouldContain("Skipped 24 event(s) the BFF's inbox had handled.");
        output.ShouldContain(ProjectionRebuildServiceTests.Drained);
        output.ShouldNotContain("web-bff");
    }

    [Fact]
    public async Task A_rebuild_without_the_typed_confirmation_is_refused()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/broker/projection/rebuild",
            new { confirm = "yes" },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("title").GetString().ShouldBe("Confirmation required");
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("bff-replay --reset");
    }

    [Fact]
    public async Task A_confirmed_rebuild_stops_runs_and_starts_the_bff_in_that_order()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/broker/projection/rebuild",
            new { confirm = "bff-replay --reset" },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonElement job = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        job.GetProperty("commandLine").GetString().ShouldBe("bff-replay --reset");

        string output = await FinishedOutputAsync(job.GetProperty("id").GetString()!);

        int stop = output.IndexOf("stop web-bff", StringComparison.Ordinal);
        int reset = output.IndexOf("Reset: the order rows", StringComparison.Ordinal);
        int start = output.IndexOf("start web-bff", StringComparison.Ordinal);

        stop.ShouldBeGreaterThan(-1);
        reset.ShouldBeGreaterThan(stop);
        start.ShouldBeGreaterThan(reset);
        output.ShouldContain(
            "Sent 24 event(s) to bff-order-events and bff-packing-events and bff-amendment-events"
            + " and bff-receipt-events.");
    }

    [Fact]
    public async Task A_host_started_over_a_journal_a_rebuild_left_starts_the_bff_as_a_listed_job()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        RebuildJournal left = ProjectionRebuildServiceTests.TemporaryJournal();
        left.Write(DateTimeOffset.UtcNow);

        try
        {
            using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services => services.AddSingleton(left)));
            HttpClient next = host.CreateClient();
            string? id = null;
            DateTime until = DateTime.UtcNow.AddSeconds(15);

            while (id is null)
            {
                JsonElement jobs = await next.GetFromJsonAsync<JsonElement>("/api/jobs", token);
                id = jobs.EnumerateArray()
                    .Where(j => j.GetProperty("commandLine").GetString() == "start web-bff")
                    .Select(j => j.GetProperty("id").GetString())
                    .FirstOrDefault();
                DateTime.UtcNow.ShouldBeLessThan(until, "the host never started the BFF");
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            string output = await FinishedOutputAsync(next, id);

            output.ShouldContain($"A projection rebuild's journal is still at {left.Path}");
            output.ShouldContain("Container commerce-web-bff-1 Started");
            left.Exists.ShouldBeFalse();
        }
        finally
        {
            left.TryDelete();
        }
    }

    private Task<string> FinishedOutputAsync(string id) => FinishedOutputAsync(client, id);

    private static async Task<string> FinishedOutputAsync(HttpClient client, string id)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(15);

        while (true)
        {
            JsonElement view = await client.GetFromJsonAsync<JsonElement>(
                $"/api/jobs/{id}",
                TestContext.Current.CancellationToken);

            if (view.GetProperty("summary").GetProperty("state").GetString() == "Exited")
            {
                return string.Join(
                    '\n',
                    view.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()));
            }

            DateTime.UtcNow.ShouldBeLessThan(until, "the job never exited");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
