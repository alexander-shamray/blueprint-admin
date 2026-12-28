using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Admin.Host.Stack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Stack;

public sealed class ScenarioLeaseServiceTests : IAsyncDisposable
{
    private static readonly RepoPaths Paths = new(
        "/repo/backend",
        "/repo/frontend",
        "/repo/backend/deploy/compose/docker-compose.yml");
    private static readonly string Prefix = $"compose -f {Paths.ComposeFile} ";
    private static readonly string Override = ComposeService.ShortTimeoutsFile(Paths.ComposeFile);

    private const string Running = """{"Service":"inventory-api","State":"running","Health":"healthy","ExitCode":0,"Publishers":[]}""";
    private const string Exited = """{"Service":"inventory-api","State":"exited","Health":"","ExitCode":0,"Publishers":[]}""";
    private const string OrderingRunning = """{"Service":"ordering-api","State":"running","Health":"healthy","ExitCode":0,"Publishers":[]}""";

    private readonly string journal = Path.Combine(
        Path.GetTempPath(),
        "blueprint-admin-tests",
        $"lease-{Guid.NewGuid():N}.json");
    private readonly FakeTimeProvider time = new();
    private readonly ComposeGate gate = new();
    private readonly JobRegistry registry;
    private readonly FakeProcessRunner fake;
    private readonly TestRunner runner;
    private readonly ScenarioLeaseService leases;
    private readonly List<bool> journalAtStart = [];

    public ScenarioLeaseServiceTests()
    {
        registry = new JobRegistry(time);
        fake = new FakeProcessRunner(registry)
            .On("docker", Prefix + "stop inventory-api", 0, " Container commerce-inventory-api-1  Stopped")
            .On(
                "docker",
                Prefix + "up -d --no-deps --wait inventory-api",
                0,
                " Container commerce-inventory-api-1  Healthy")
            .On(
                "docker",
                $"compose -f {Paths.ComposeFile} -f {Override} up -d --no-deps --wait ordering-api",
                0,
                " Container commerce-ordering-api-1  Healthy")
            .On(
                "docker",
                Prefix + "up -d --no-deps --wait ordering-api",
                0,
                " Container commerce-ordering-api-1  Healthy")
            .On("docker", Prefix + "ps -a --format json", 0, Running, OrderingRunning);
        runner = new TestRunner(fake, registry) { OnStart = spec => journalAtStart.Add(File.Exists(journal)) };
        ComposeService compose = new(runner, Paths, time);
        leases = new ScenarioLeaseService(compose, gate, journal, time, NullLogger<ScenarioLeaseService>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        leases.Dispose();
        await fake.DisposeAsync();

        // A test that is refused before anything is written never creates the directory, and File.Delete does not forgive that.
        if (File.Exists(journal))
        {
            File.Delete(journal);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<AcquireResult> Acquire(
        string change = ScenarioControl.StopInventory,
        int seconds = 120,
        CancellationToken? token = null) =>
        leases.AcquireAsync([change], TimeSpan.FromSeconds(seconds), "a run", token ?? Token);

    private Task<AcquireResult> AcquireBoth(int seconds = 120) =>
        leases.AcquireAsync(
            [ScenarioControl.ShortWaits, ScenarioControl.StopInventory],
            TimeSpan.FromSeconds(seconds),
            "a run",
            Token);

    [Fact]
    public async Task A_lease_stops_the_service_after_the_journal_is_on_disk_and_holds_the_gate()
    {
        AcquireResult result = await Acquire();

        result.Outcome.ShouldBe(AcquireOutcome.Held);
        result.Lease!.Services.ShouldBe(["inventory-api"]);
        result.Lease.Changes.ShouldBe([ScenarioControl.StopInventory]);
        result.Lease.Label.ShouldBe("a run");
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "stop inventory-api");
        journalAtStart.First().ShouldBeTrue("the journal was not written before the first command of the change");
        File.Exists(journal).ShouldBeTrue();
        leases.Current!.Id.ShouldBe(result.Lease.Id);
        gate.Claim("up", () => throw new InvalidOperationException("no job may start under a lease")).Kind.ShouldBe(ComposeGate.LeaseKind);
    }

    [Fact]
    public async Task A_first_change_that_cannot_be_started_leaves_no_journal_behind()
    {
        runner.OnStart = _ => throw new InvalidOperationException("docker cannot be started");

        await Should.ThrowAsync<InvalidOperationException>(() => Acquire());

        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
        runner.OnStart = null;
        (await Acquire()).Outcome.ShouldBe(AcquireOutcome.Held);
    }

    [Fact]
    public async Task The_short_waits_change_recreates_ordering_with_the_override_and_restores_without_it()
    {
        (await Acquire(ScenarioControl.ShortWaits)).Outcome.ShouldBe(AcquireOutcome.Held);
        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);

        string[] lines = [.. runner.Started.Select(s => string.Join(' ', s.Arguments))];
        lines.ShouldContain($"compose -f {Paths.ComposeFile} -f {Override} up -d --no-deps --wait ordering-api");
        lines.ShouldContain(Prefix + "up -d --no-deps --wait ordering-api");
    }

    [Fact]
    public async Task A_lease_of_two_changes_applies_them_in_order_and_restores_the_last_first()
    {
        AcquireResult held = await AcquireBoth();

        held.Outcome.ShouldBe(AcquireOutcome.Held);
        held.Lease!.Services.ShouldBe(["ordering-api", "inventory-api"]);
        held.Lease.Title.ShouldBe("The saga's waits shortened + Inventory stopped");
        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);

        string[] lines = [.. runner.Started.Where(s => !s.Arguments.Contains("ps")).Select(s => string.Join(
            ' ',
            s.Arguments))];
        lines.ShouldBe(
        [
            $"compose -f {Paths.ComposeFile} -f {Override} up -d --no-deps --wait ordering-api",
            Prefix + "stop inventory-api",
            Prefix + "up -d --no-deps --wait inventory-api",
            Prefix + "up -d --no-deps --wait ordering-api",
        ]);
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_change_that_fails_undoes_both_and_leaves_no_lease()
    {
        runner.FailIf = spec => spec.Arguments.Contains("stop");

        AcquireResult result = await AcquireBoth();

        result.Outcome.ShouldBe(AcquireOutcome.Failed);
        result.Detail!.ShouldContain("The changes were undone.");
        string[] lines = [.. runner.Started.Where(s => !s.Arguments.Contains("ps")).Select(s => string.Join(
            ' ',
            s.Arguments))];
        lines.ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        lines[^1].ShouldBe(Prefix + "up -d --no-deps --wait ordering-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_change_that_cannot_be_started_undoes_both_and_leaves_no_lease()
    {
        CannotStart(spec => spec.Arguments.Contains("stop"));

        AcquireResult result = await AcquireBoth();

        result.Outcome.ShouldBe(AcquireOutcome.Failed);
        string detail = result.Detail.ShouldNotBeNull();
        detail.ShouldContain("could not be started");
        detail.ShouldContain("The changes were undone.");
        Commands()[^1].ShouldBe(Prefix + "up -d --no-deps --wait ordering-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    /// <summary>
    /// Makes the runner throw at the start of the commands <paramref name="which"/> picks, as with no executable.
    /// </summary>
    private void CannotStart(Func<ProcessSpec, bool> which) =>
        runner.OnStart = spec =>
        {
            if (which(spec))
            {
                throw new InvalidOperationException("docker cannot be started");
            }
        };

    private static bool IsRestore(ProcessSpec spec) =>
        spec.Arguments.Contains("up") && spec.Arguments.Contains("--wait");

    private Task<AddResult> Add(string change = ScenarioControl.StopInventory, CancellationToken? token = null) =>
        leases.AddChangeAsync(change, token ?? Token);

    private string[] Commands() =>
        [.. runner.Started.Where(s => !s.Arguments.Contains("ps")).Select(s => string.Join(' ', s.Arguments))];

    [Fact]
    public async Task A_change_added_to_a_held_lease_is_journaled_before_it_runs_and_the_deadline_does_not_move()
    {
        AcquireResult held = await Acquire(ScenarioControl.ShortWaits, seconds: 300);
        string? journalWhenStopStarted = null;
        runner.OnStart = spec =>
        {
            if (spec.Arguments.Contains("stop"))
            {
                journalWhenStopStarted = File.ReadAllText(journal);
            }
        };
        time.Advance(TimeSpan.FromSeconds(40));

        AddResult added = await Add();

        added.Outcome.ShouldBe(AddOutcome.Held);
        added.Lease!.Id.ShouldBe(held.Lease!.Id);
        added.Lease.Changes.ShouldBe([ScenarioControl.ShortWaits, ScenarioControl.StopInventory]);
        added.Lease.Services.ShouldBe(["ordering-api", "inventory-api"]);
        added.Lease.ExpiresAt.ShouldBe(held.Lease.ExpiresAt);
        journalWhenStopStarted.ShouldNotBeNull().ShouldContain("stop-inventory");
        Commands().ShouldContain(Prefix + "stop inventory-api");
        leases.Current!.Changes.ShouldBe([ScenarioControl.ShortWaits, ScenarioControl.StopInventory]);
    }

    [Fact]
    public async Task A_change_added_later_is_undone_first_and_the_earlier_one_after_it()
    {
        await Acquire(ScenarioControl.ShortWaits);
        await Add();

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);

        Commands().ShouldBe(
        [
            $"compose -f {Paths.ComposeFile} -f {Override} up -d --no-deps --wait ordering-api",
            Prefix + "stop inventory-api",
            Prefix + "up -d --no-deps --wait inventory-api",
            Prefix + "up -d --no-deps --wait ordering-api",
        ]);
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_change_off_the_table_or_already_in_the_lease_is_refused_and_runs_nothing()
    {
        await Acquire(ScenarioControl.StopInventory);
        int before = runner.Started.Count;

        (await Add("nothing-else")).Outcome.ShouldBe(AddOutcome.UnknownChange);
        AddResult twice = await Add(ScenarioControl.StopInventory);

        twice.Outcome.ShouldBe(AddOutcome.UnknownChange);
        twice.Detail!.ShouldContain("already holds");
        runner.Started.Count.ShouldBe(before);
    }

    [Fact]
    public async Task A_change_added_with_no_lease_held_is_refused()
    {
        AddResult result = await Add();

        result.Outcome.ShouldBe(AddOutcome.NothingHeld);
        runner.Started.ShouldBeEmpty();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_change_added_to_a_lease_whose_restore_failed_is_refused()
    {
        await Acquire(ScenarioControl.ShortWaits);
        runner.FailIf = spec => spec.Arguments.Contains("--wait") && spec.Arguments.Contains("up");
        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Failed);
        runner.FailIf = null;
        int before = runner.Started.Count;

        AddResult result = await Add();

        result.Outcome.ShouldBe(AddOutcome.NothingHeld);
        result.Detail!.ShouldContain("being restored");
        runner.Started.Count.ShouldBe(before);
    }

    [Fact]
    public async Task A_lease_whose_change_ran_past_its_deadline_is_undone_and_a_change_queued_behind_it_stops_nothing()
    {
        runner.Hang = spec => spec.Arguments.Contains("ordering-api") && runner.HungJobs.Count == 0;
        Task<AcquireResult> acquiring = Acquire(ScenarioControl.ShortWaits, seconds: 120);
        await WaitUntilAsync(() => runner.HungJobs.Count == 1);
        Task<AddResult> adding = Add();

        time.Advance(TimeSpan.FromSeconds(121));
        runner.HungJobs[0].MarkExited(0);
        AcquireResult acquired = await acquiring;

        acquired.Outcome.ShouldBe(AcquireOutcome.Failed);
        acquired.Detail!.ShouldContain("longer than the hold");
        (await adding).Outcome.ShouldBe(AddOutcome.NothingHeld);
        Commands().ShouldNotContain(Prefix + "stop inventory-api");
        await WaitUntilAsync(() => leases.Current is null);
    }

    [Fact]
    public async Task An_added_change_that_fails_when_its_undo_fails_too_keeps_the_lease_and_a_retry_undoes_each_change_once()
    {
        await Acquire(ScenarioControl.ShortWaits);
        runner.FailIf = spec => spec.Arguments.Contains("stop") || (spec.Arguments.Contains("--wait") && spec.Arguments.Contains("up"));

        AddResult result = await Add();

        result.Outcome.ShouldBe(AddOutcome.Failed);
        result.Detail!.ShouldContain("could not be undone");
        leases.Current!.RestoreError.ShouldNotBeNull();
        File.Exists(journal).ShouldBeTrue();
        (await Add(ScenarioControl.ShortWaits)).Outcome.ShouldBe(AddOutcome.NothingHeld);

        runner.FailIf = null;

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
        Commands().Count(line => line == Prefix + "up -d --no-deps --wait ordering-api").ShouldBe(1);
    }

    [Fact]
    public async Task An_added_change_that_fails_undoes_every_change_the_lease_made()
    {
        await Acquire(ScenarioControl.ShortWaits);
        runner.FailIf = spec => spec.Arguments.Contains("stop");

        AddResult result = await Add();

        result.Outcome.ShouldBe(AddOutcome.Failed);
        result.Detail!.ShouldContain("The changes were undone.");
        string[] lines = Commands();
        lines.ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        lines[^1].ShouldBe(Prefix + "up -d --no-deps --wait ordering-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task An_added_change_that_cannot_be_started_undoes_every_change_the_lease_made()
    {
        await Acquire(ScenarioControl.ShortWaits);
        CannotStart(spec => spec.Arguments.Contains("stop"));

        AddResult result = await Add();

        result.Outcome.ShouldBe(AddOutcome.Failed);
        string detail = result.Detail.ShouldNotBeNull();
        detail.ShouldContain("could not be started");
        detail.ShouldContain("The changes were undone.");
        Commands()[^1].ShouldBe(Prefix + "up -d --no-deps --wait ordering-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task An_added_change_that_never_finishes_is_ended_then_the_lease_is_undone()
    {
        await Acquire(ScenarioControl.ShortWaits, seconds: 600);
        runner.Hang = spec => spec.Arguments.Contains("stop");

        Task<AddResult> adding = Add();
        await WaitUntilAsync(() => runner.Started.Any(s => s.Arguments.Contains("stop")));
        time.Advance(ScenarioLeaseService.JobCap);
        AddResult result = await adding;

        result.Outcome.ShouldBe(AddOutcome.Failed);
        result.Detail!.ShouldContain("did not finish within 180 seconds");
        runner.Stopped.ShouldHaveSingleItem().Spec.Arguments.ShouldContain("stop");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_request_cancelled_mid_added_change_is_undone_before_the_cancellation_ends_it()
    {
        await Acquire(ScenarioControl.ShortWaits);
        using CancellationTokenSource cancel = new();
        runner.OnStart = spec =>
        {
            if (spec.Arguments.Contains("stop"))
            {
                cancel.Cancel();
            }
        };
        runner.Hang = spec => spec.Arguments.Contains("stop");

        await Should.ThrowAsync<OperationCanceledException>(() => Add(token: cancel.Token));

        runner.Stopped.ShouldHaveSingleItem().Spec.Arguments.ShouldContain("stop");
        Commands().ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_journal_holding_an_added_change_is_restored_whole_at_the_next_start()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(
            journal,
            $$"""{"id":"abc","changes":["short-waits","stop-inventory"],"label":"a run","since":"{{time.GetUtcNow():O}}","expiresAt":"{{time.GetUtcNow().AddMinutes(5):O}}"}""",
            Token);

        await leases.ReconcileAsync();

        Commands().ShouldBe(
            [
                Prefix + "up -d --no-deps --wait inventory-api",
                Prefix + "up -d --no-deps --wait ordering-api"
            ]);
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_restore_that_fails_on_the_last_change_keeps_the_first_unrestored_and_the_lease()
    {
        await AcquireBoth();
        runner.FailIf = spec => spec.Arguments.Contains("up") && spec.Arguments.Contains("inventory-api");

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Failed);

        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldNotContain(Prefix + "up -d --no-deps --wait ordering-api");
        leases.Current.ShouldNotBeNull();
        File.Exists(journal).ShouldBeTrue();
    }

    [Fact]
    public async Task A_restore_starts_the_service_again_removes_the_journal_and_frees_the_gate()
    {
        await Acquire();

        RestoreResult result = await leases.RestoreAsync();

        result.Outcome.ShouldBe(RestoreOutcome.Restored);
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
        bool started = false;
        gate.Claim(
            "up",
            () =>
            {
                started = true;

                return registry.Create(new ProcessSpec("docker", [], "/"));
            });
        started.ShouldBeTrue();
    }

    [Fact]
    public async Task A_restore_with_nothing_held_is_harmless()
    {
        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.NothingHeld);
        runner.Started.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_second_lease_is_refused_naming_the_first()
    {
        await Acquire();

        AcquireResult second = await Acquire(ScenarioControl.ShortWaits);

        second.Outcome.ShouldBe(AcquireOutcome.Busy);
        second.Busy!.Kind.ShouldBe(ComposeGate.LeaseKind);
        runner.Started.ShouldNotContain(s => s.Arguments.Contains("ordering-api"));
    }

    [Fact]
    public async Task A_lease_is_refused_while_another_compose_job_runs_and_starts_nothing()
    {
        Job running = registry.Create(new ProcessSpec("docker", ["compose", "up"], "/"));
        gate.Claim("up", () => running);

        AcquireResult result = await Acquire();

        result.Outcome.ShouldBe(AcquireOutcome.Busy);
        result.Busy!.Kind.ShouldBe("up");
        runner.Started.ShouldBeEmpty();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task No_change_and_the_same_change_twice_are_refused_before_anything_runs()
    {
        (await leases.AcquireAsync([], TimeSpan.FromSeconds(60), null, Token)).Outcome.ShouldBe(AcquireOutcome.UnknownChange);
        (await leases.AcquireAsync(
            [ScenarioControl.StopInventory, ScenarioControl.StopInventory],
            TimeSpan.FromSeconds(60),
            null,
            Token))
            .Outcome.ShouldBe(AcquireOutcome.UnknownChange);

        runner.Started.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("nothing-else", 60, AcquireOutcome.UnknownChange)]
    [InlineData(ScenarioControl.StopInventory, 0, AcquireOutcome.BadHold)]
    [InlineData(ScenarioControl.StopInventory, 601, AcquireOutcome.BadHold)]
    public async Task A_change_off_the_table_and_a_hold_off_its_bounds_are_refused_before_anything_runs(
        string change,
        int seconds,
        AcquireOutcome expected)
    {
        AcquireResult result = await Acquire(change, seconds);

        result.Outcome.ShouldBe(expected);
        runner.Started.ShouldBeEmpty();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_change_that_fails_is_undone_and_leaves_no_lease()
    {
        runner.FailIf = spec => spec.Arguments.Contains("stop");

        AcquireResult result = await Acquire();

        result.Outcome.ShouldBe(AcquireOutcome.Failed);
        result.Detail!.ShouldContain("The changes were undone.");
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_request_that_is_cancelled_mid_change_is_undone_before_the_cancellation_ends_it()
    {
        using CancellationTokenSource cancel = new();
        runner.OnStart = spec =>
        {
            if (spec.Arguments.Contains("stop"))
            {
                cancel.Cancel();
            }
        };
        runner.Hang = spec => spec.Arguments.Contains("stop");

        await Should.ThrowAsync<OperationCanceledException>(() => Acquire(token: cancel.Token));

        // The change is ended before it is undone, so the restore never runs beside the command it undoes.
        runner.Stopped.ShouldHaveSingleItem().Spec.Arguments.ShouldContain("stop");
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_restore_that_fails_keeps_the_lease_the_journal_and_the_gate_and_says_why_then_a_retry_ends_it()
    {
        await Acquire();
        runner.FailIf = spec => spec.Arguments.Contains("--wait") && spec.Arguments.Contains("inventory-api") && spec.Arguments.Contains("up");

        RestoreResult failed = await leases.RestoreAsync();

        failed.Outcome.ShouldBe(RestoreOutcome.Failed);
        leases.Current!.RestoreError!.ShouldContain("exited with 1");
        File.Exists(journal).ShouldBeTrue();
        gate.Claim("down", () => throw new InvalidOperationException("the gate must stay held")).Kind.ShouldBe(ComposeGate.LeaseKind);

        runner.FailIf = null;

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_change_that_never_finishes_is_ended_then_undone_and_its_lease_is_not_held_past_the_hold()
    {
        runner.Hang = spec => spec.Arguments.Contains("stop");

        Task<AcquireResult> acquiring = Acquire(seconds: 5);
        await WaitUntilAsync(() => runner.Started.Any(s => s.Arguments.Contains("stop")));
        leases.Current!.ExpiresAt.ShouldBe(time.GetUtcNow().AddSeconds(5));

        time.Advance(ScenarioLeaseService.JobCap);
        AcquireResult result = await acquiring;

        result.Outcome.ShouldBe(AcquireOutcome.Failed);
        result.Detail!.ShouldContain("did not finish within 180 seconds");
        runner.Stopped.ShouldHaveSingleItem().Spec.Arguments.ShouldContain("stop");
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
        leases.Current.ShouldBeNull();
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_lease_whose_restore_failed_is_tried_again_on_its_own_until_it_works()
    {
        await Acquire();
        runner.FailIf = spec => spec.Arguments.Contains("--wait") && spec.Arguments.Contains("up");

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Failed);
        leases.Current.ShouldNotBeNull();

        time.Advance(ScenarioLeaseService.RetryAfter);
        await WaitUntilAsync(() => leases.Current is { RestoreError: not null } && runner.Started.Count(s => s.Arguments.Contains("up")) >= 2);
        leases.Current.ShouldNotBeNull("a retry that fails again keeps the lease");

        runner.FailIf = null;
        time.Advance(ScenarioLeaseService.RetryAfter);
        await WaitUntilAsync(() => leases.Current is null);

        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_restore_whose_service_is_not_running_afterwards_is_a_failure_not_a_success()
    {
        await Acquire();
        runner.PsLines = [Exited, OrderingRunning];

        RestoreResult result = await leases.RestoreAsync();

        result.Outcome.ShouldBe(RestoreOutcome.Failed);
        result.Detail!.ShouldContain("is not running after the restore");
        File.Exists(journal).ShouldBeTrue();
    }

    [Fact]
    public async Task An_added_change_that_ends_past_the_deadline_undoes_the_lease()
    {
        await Acquire(ScenarioControl.ShortWaits, seconds: 120);
        runner.Hang = spec => spec.Arguments.Contains("stop") && runner.HungJobs.Count == 0;
        Task<AddResult> adding = Add();
        await WaitUntilAsync(() => runner.HungJobs.Count == 1);

        time.Advance(TimeSpan.FromSeconds(121));
        runner.HungJobs[0].MarkExited(0);
        AddResult result = await adding;

        result.Outcome.ShouldBe(AddOutcome.Failed);
        result.Detail!.ShouldContain("longer than the hold");
        await WaitUntilAsync(() => leases.Current is null);
        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_restore_whose_check_does_not_answer_gives_composes_reason_and_not_a_stopped_service()
    {
        await Acquire();
        runner.FailIf = spec => spec.Arguments.Contains("ps");

        RestoreResult result = await leases.RestoreAsync();

        result.Outcome.ShouldBe(RestoreOutcome.Failed);
        string detail = result.Detail.ShouldNotBeNull();
        detail.ShouldContain("fake: forced failure");
        detail.ShouldNotContain("is not running");
    }

    [Fact]
    public async Task A_lease_restores_itself_at_its_deadline()
    {
        await Acquire(seconds: 90);

        time.Advance(TimeSpan.FromSeconds(89));
        leases.Current.ShouldNotBeNull();

        time.Advance(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => leases.Current is null);

        File.Exists(journal).ShouldBeFalse();
        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
    }

    [Fact]
    public async Task A_deadline_restore_that_cannot_be_started_keeps_the_lease_says_why_and_is_tried_again()
    {
        await Acquire(seconds: 90);
        CannotStart(IsRestore);

        time.Advance(TimeSpan.FromSeconds(91));
        await WaitUntilAsync(() => leases.Current is { RestoreError: not null });

        leases.Current!.RestoreError!.ShouldContain("could not be started");
        File.Exists(journal).ShouldBeTrue();
        Claim claim = gate.Claim("up", () => throw new InvalidOperationException("the gate must stay held"));
        claim.Kind.ShouldBe(ComposeGate.LeaseKind);

        runner.OnStart = null;
        time.Advance(ScenarioLeaseService.RetryAfter);
        await WaitUntilAsync(() => leases.Current is null);

        File.Exists(journal).ShouldBeFalse();
    }

    [Fact]
    public async Task A_restore_whose_check_cannot_be_started_keeps_the_lease_and_says_why()
    {
        await Acquire();
        CannotStart(spec => spec.Arguments.Contains("ps"));

        RestoreResult failed = await leases.RestoreAsync();

        failed.Outcome.ShouldBe(RestoreOutcome.Failed);
        failed.Detail!.ShouldContain("could not be started");
        File.Exists(journal).ShouldBeTrue();

        runner.OnStart = null;

        (await leases.RestoreAsync()).Outcome.ShouldBe(RestoreOutcome.Restored);
        leases.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_journal_a_dead_host_left_is_restored_at_the_next_start()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(
            journal,
            $$"""{"id":"abc","change":"stop-inventory","label":"a run","since":"{{time.GetUtcNow():O}}","expiresAt":"{{time.GetUtcNow().AddMinutes(2):O}}"}""",
            Token);

        await leases.ReconcileAsync();

        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldBe(
            [
                Prefix + "up -d --no-deps --wait inventory-api",
                Prefix + "ps -a --format json"
            ]);
        File.Exists(journal).ShouldBeFalse();
        leases.Current.ShouldBeNull();
        gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Kind.ShouldBe("up");
    }

    [Fact]
    public async Task A_journal_the_gate_would_not_let_the_start_restore_is_tried_again_when_the_job_ends()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(
            journal,
            $$"""{"id":"abc","change":"stop-inventory","label":"a run","since":"{{time.GetUtcNow():O}}","expiresAt":"{{time.GetUtcNow().AddMinutes(2):O}}"}""",
            Token);
        Job busy = gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Job;

        await leases.ReconcileAsync();

        File.Exists(journal).ShouldBeTrue();
        runner.Started.ShouldBeEmpty();

        busy.MarkExited(0);
        time.Advance(ScenarioLeaseService.RetryAfter + TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => !File.Exists(journal));

        runner.Started.Select(s => string.Join(' ', s.Arguments)).ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
    }

    [Fact]
    public async Task A_journal_whose_restore_cannot_be_started_at_the_start_is_tried_again()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(journal, DeadHostJournal(), Token);
        CannotStart(IsRestore);

        await leases.ReconcileAsync();

        File.Exists(journal).ShouldBeTrue();
        leases.Current.ShouldBeNull();

        runner.OnStart = null;
        time.Advance(ScenarioLeaseService.RetryAfter + TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => !File.Exists(journal));

        Commands().Count(line => line == Prefix + "up -d --no-deps --wait inventory-api").ShouldBe(2);
    }

    [Fact]
    public async Task A_journal_another_process_holds_open_at_the_start_is_tried_again_once_it_is_free()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(journal, DeadHostJournal(), Token);

        using (new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await leases.ReconcileAsync();

            runner.Started.ShouldBeEmpty();
            leases.Current.ShouldBeNull();
        }

        File.Exists(journal).ShouldBeTrue();
        time.Advance(ScenarioLeaseService.RetryAfter + TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => !File.Exists(journal));

        Commands().ShouldContain(Prefix + "up -d --no-deps --wait inventory-api");
    }

    [Fact]
    public async Task A_lease_is_refused_while_a_journal_the_start_has_not_restored_waits_and_taken_once_it_is()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        string left = DeadHostJournal();
        await File.WriteAllTextAsync(journal, left, Token);
        Job busy = gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Job;
        await leases.ReconcileAsync();
        busy.MarkExited(0);

        AcquireResult refused = await Acquire(ScenarioControl.ShortWaits);

        refused.Outcome.ShouldBe(AcquireOutcome.Unrestored);
        refused.Detail.ShouldNotBeNull().ShouldContain(journal);
        runner.Started.ShouldBeEmpty();
        (await File.ReadAllTextAsync(journal, Token)).ShouldBe(left);

        time.Advance(ScenarioLeaseService.RetryAfter + TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => !File.Exists(journal));

        (await Acquire(ScenarioControl.ShortWaits)).Outcome.ShouldBe(AcquireOutcome.Held);
    }

    [Fact]
    public async Task A_lease_is_refused_while_a_journal_left_for_a_person_is_on_disk_and_does_not_overwrite_it()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        string left = DeadHostJournal("stop-everything");
        await File.WriteAllTextAsync(journal, left, Token);
        await leases.ReconcileAsync();

        AcquireResult refused = await Acquire();

        refused.Outcome.ShouldBe(AcquireOutcome.Unrestored);
        runner.Started.ShouldBeEmpty();
        (await File.ReadAllTextAsync(journal, Token)).ShouldBe(left);
    }

    /// <summary>The journal a host that died holding <paramref name="change"/> leaves, due in two minutes.</summary>
    private string DeadHostJournal(string change = ScenarioControl.StopInventory)
    {
        string since = time.GetUtcNow().ToString("O");
        string due = time.GetUtcNow().AddMinutes(2).ToString("O");

        return $$"""{"id":"abc","change":"{{change}}","since":"{{since}}","expiresAt":"{{due}}"}""";
    }

    [Fact]
    public async Task A_journal_that_cannot_be_deleted_keeps_the_lease_and_the_gate_and_arms_a_retry()
    {
        Assert.SkipUnless(
            OperatingSystem.IsWindows(),
            "Only Windows refuses to delete a read-only file for every account.");
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(
            journal,
            $$"""{"id":"abc","change":"stop-inventory","label":"a run","since":"{{time.GetUtcNow():O}}","expiresAt":"{{time.GetUtcNow().AddMinutes(2):O}}"}""",
            Token);
        File.SetAttributes(journal, FileAttributes.ReadOnly);

        try
        {
            await leases.ReconcileAsync();

            leases.Current.ShouldNotBeNull();
            leases.Current.RestoreError.ShouldNotBeNull().ShouldContain("could not be deleted");
            gate.Claim("up", () => registry.Create(new ProcessSpec("docker", [], "/"))).Kind.ShouldBe(ComposeGate.LeaseKind);

            File.SetAttributes(journal, FileAttributes.Normal);
            time.Advance(ScenarioLeaseService.RetryAfter + TimeSpan.FromSeconds(1));
            await WaitUntilAsync(() => leases.Current is null);

            File.Exists(journal).ShouldBeFalse();
        }
        finally
        {
            if (File.Exists(journal))
            {
                File.SetAttributes(journal, FileAttributes.Normal);
            }
        }
    }

    [Fact]
    public async Task A_start_with_no_journal_does_nothing()
    {
        await leases.ReconcileAsync();

        runner.Started.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_journal_naming_a_change_this_host_does_not_know_is_left_for_a_person()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllTextAsync(
            journal,
            """{"id":"abc","change":"stop-everything","since":"2026-10-16T00:00:00Z","expiresAt":"2026-10-16T"""
            + """00:05:00Z"}""",
            Token);

        await leases.ReconcileAsync();

        runner.Started.ShouldBeEmpty();
        File.Exists(journal).ShouldBeTrue();
    }

    [Fact]
    public void Every_change_on_the_table_restores_with_the_one_line_for_its_service()
    {
        ComposeService compose = new(new FakeProcessRunner(registry), Paths, time);

        foreach (ScenarioChange change in ScenarioControl.Table.Values)
        {
            string[] arguments = [.. change.Restore(compose).Spec.Arguments];

            arguments.ShouldBe(["compose", "-f", Paths.ComposeFile, "up", "-d", "--no-deps", "--wait", change.Service]);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, Token);
        }

        condition().ShouldBeTrue();
    }

    /// <summary>Wraps the fake runner to see a start as it happens, to fail or hang chosen commands, and to change what ps says.</summary>
    private sealed class TestRunner(FakeProcessRunner inner, JobRegistry registry) : IProcessRunner
    {
        // A deadline's restore starts and stops on a pool thread while the test reads, so one lock guards every list.
        private readonly Lock gate = new();
        private readonly List<ProcessSpec> started = [];
        private readonly List<Job> hungJobs = [];
        private readonly List<Job> stopped = [];

        public Action<ProcessSpec>? OnStart { get; set; }

        public Func<ProcessSpec, bool>? FailIf { get; set; }

        public Func<ProcessSpec, bool>? Hang { get; set; }

        /// <summary>The jobs <see cref="Hang"/> held open, in start order, for a test to let go of.</summary>
        public IReadOnlyList<Job> HungJobs
        {
            get
            {
                lock (gate)
                {
                    return [.. hungJobs];
                }
            }
        }

        public string[]? PsLines { get; set; }

        public IReadOnlyList<ProcessSpec> Started
        {
            get
            {
                lock (gate)
                {
                    return [.. started];
                }
            }
        }

        public Job Start(ProcessSpec spec)
        {
            lock (gate)
            {
                started.Add(spec);
            }

            OnStart?.Invoke(spec);

            if (Hang?.Invoke(spec) == true)
            {
                Job hung = registry.Create(spec);

                lock (gate)
                {
                    hungJobs.Add(hung);
                }

                return hung;
            }

            if (FailIf?.Invoke(spec) == true)
            {
                Job failed = registry.Create(spec);
                failed.Append(OutputStream.Stderr, "fake: forced failure");
                failed.MarkExited(1);

                return failed;
            }

            if (PsLines is { } lines && spec.Arguments.Contains("ps"))
            {
                Job ps = registry.Create(spec);

                foreach (string line in lines)
                {
                    ps.Append(OutputStream.Stdout, line);
                }

                ps.MarkExited(0);

                return ps;
            }

            return inner.Start(spec);
        }

        public IReadOnlyList<Job> Stopped
        {
            get
            {
                lock (gate)
                {
                    return [.. stopped];
                }
            }
        }

        public Task StopAsync(Job job, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                stopped.Add(job);
            }

            return inner.StopAsync(job, cancellationToken);
        }
    }
}
