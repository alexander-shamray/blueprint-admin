using System.Globalization;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Jobs;
using Microsoft.Extensions.Options;

namespace Admin.Host.Broker;

/// <summary>
/// The BFF's order projection put right, as one job (run-locally.md, "Rebuild the BFF's order projection"): a repair,
/// or a rebuild between a stop and a start of the BFF, ended by watching <see cref="PlatformQueues.BffProjections"/>.
/// </summary>
public sealed class ProjectionRebuildService(
    ComposeService compose,
    ComposeGate composeGate,
    IProcessRunner runner,
    BrokerService broker,
    JobRegistry registry,
    RepoPaths paths,
    RebuildJournal journal,
    IOptions<AdminOptions> options,
    TimeProvider time)
{
    public static readonly TimeSpan DrainInterval = TimeSpan.FromSeconds(3);

    public static readonly TimeSpan DrainCap = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long the tool may run before it is stopped (<see cref="JobCap"/>): a hung tool would otherwise keep the
    /// rebuild's claim, and the BFF it stopped, until a restart. Stopped, it is the tool not finishing: the BFF starts.
    /// </summary>
    public static readonly TimeSpan ReplayCap = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The Compose service that consumes <see cref="PlatformQueues.BffProjections"/>, owned by
    /// deploy/compose/services/web-bff.yml.
    /// </summary>
    public const string BffService = "web-bff";

    /// <summary>What a person types to confirm a rebuild, spelled as the command is.</summary>
    public const string RebuildConfirm = "bff-replay --reset";

    /// <summary>The kind the start-time <c>start web-bff</c> claims <see cref="ComposeGate"/> under.</summary>
    public const string RestartKind = "BFF restart";

    /// <summary>
    /// What the tool cannot do, each line with the words of blueprint-backend's <c>tools/bff-replay/README.md</c> it
    /// restates. The drift gate reads the README for every anchor (tests/Admin.Host.Tests/Drift/ReplayDriftTests.cs), so
    /// a limit the owner stops stating fails there rather than staying on screen.
    /// </summary>
    public static readonly ReplayLimit[] Limits =
    [
        new(
            "A replay reaches back one outbox window and no further: an order whose every event is older than that window is not restored by any run.",
            "A replay reaches back one outbox window and no further"),
        new(
            "A rebuild deletes the projection's order rows first, so it costs every order older than the window; a repair deletes nothing.",
            "it costs every order older than the window"),
        new(
            "A rebuild keeps bff.Products: a product name that is wrong is deleted by hand before the run, and only products Catalog's window still holds come back.",
            "--reset keeps bff.Products"),
        new(
            "A rebuild needs the BFF's consumption stopped while it runs, so the console stops web-bff, runs the tool and starts web-bff again, even when the tool fails.",
            "--reset needs the BFF's consumption stopped"),
    ];

    private readonly Lock gate = new();
    private Claim? current;

    public static ProjectionPlan Plan() =>
        new(PlatformQueues.BffProjections, RebuildConfirm, [.. Limits.Select(l => l.Text)]);

    /// <summary>
    /// Starts a run. Two at once would delete and send over each other, so a run still going answers instead: the same
    /// kind of run is returned as it is (a second click is idempotent), and a different kind is <see cref="Claim.Kind"/>
    /// saying so, for the caller to refuse rather than show the wrong job under a confirmed request. A rebuild stops and
    /// starts the BFF, so it also claims <see cref="ComposeGate"/>, and a reset, Up or Down still going answers the same
    /// way; a repair touches no service and claims nothing there.
    /// </summary>
    public Claim Start(RebuildMode mode)
    {
        lock (gate)
        {
            if (current is { Job.Status.State: JobState.Running } running)
            {
                return running;
            }

            Claim claim = mode == RebuildMode.Rebuild
                ? composeGate.Claim(Kind(mode), () => Begin(mode))
                : new Claim(Begin(mode), Kind(mode));

            if (claim.Kind == Kind(mode))
            {
                current = claim;
            }

            return claim;
        }
    }

    /// <summary>How a run is named in a refusal, and the kind <see cref="Claim.Answer"/> is asked for.</summary>
    public static string Kind(RebuildMode mode) => mode.ToString().ToLowerInvariant();

    private Job Begin(RebuildMode mode)
    {
        string[] arguments = mode == RebuildMode.Rebuild ? ["--reset"] : [];
        Job job = registry.Create(new ProcessSpec("bff-replay", arguments, paths.BackendDir)
        {
            Steps = mode == RebuildMode.Rebuild ? [$"stop {BffService}", "bff-replay", $"start {BffService}"] : ["bff-replay"],
        });
        _ = Task.Run(() => RunAsync(job, mode));

        return job;
    }

    private async Task RunAsync(Job job, RebuildMode mode)
    {
        try
        {
            bool ok = mode == RebuildMode.Repair ? await ReplayAsync(job, reset: false) : await RebuildAsync(job);

            if (ok)
            {
                await WatchDrainAsync(job);
            }

            job.MarkExited(ok ? 0 : 1);
        }
        catch (Exception ex)
        {
            job.Append(OutputStream.Stderr, $"projection rebuild failed: {ex.Message}");
            job.MarkExited(-1);
        }
    }

    /// <summary>
    /// Stop, run, start. The BFF is started again whether or not the tool finished, or a partial projection becomes
    /// an outage. <see cref="RebuildJournal"/> is written before the stop and deleted once the start has run, so a host
    /// ending between, or a stop that did not finish, leaves it for <see cref="Reconcile"/> at the next host start.
    /// </summary>
    private async Task<bool> RebuildAsync(Job job)
    {
        journal.Write(time.GetUtcNow());

        if (!await StepAsync(job, compose.Stop(BffService)))
        {
            return false;
        }

        bool replayed = await ReplayAsync(job, reset: true);

        if (!replayed)
        {
            job.Append(
                OutputStream.Stderr,
                "The tool did not finish; the BFF is started again and the projection may be partial. "
                + "Read the tool's lines above before another run.");
        }

        bool started = await StepAsync(job, compose.Start(BffService));
        ForgetJournal(job);

        return replayed && started;
    }

    /// <summary>
    /// At host start, the BFF a run stopped with no start after it (spec §5.5): with the journal present, a listed
    /// <c>start web-bff</c> under <see cref="ComposeGate"/>. Null with no journal; else the restart's claim, or the one
    /// holding the gate, for the caller to try again.
    /// </summary>
    public Claim? Reconcile() => journal.Exists ? composeGate.Claim(RestartKind, BeginRestart) : null;

    private Job BeginRestart()
    {
        ProcessSpec spec = new("start", [BffService], paths.BackendDir) { Steps = [$"start {BffService}"] };
        Job job = registry.Create(spec);
        _ = Task.Run(() => RestartAsync(job));

        return job;
    }

    private async Task RestartAsync(Job job)
    {
        try
        {
            job.Append(
                OutputStream.Stdout,
                $"A projection rebuild's journal is still at {journal.Path}, "
                + $"so {BffService} may have been left stopped (the host ended, the stop did not finish, "
                + "or the journal could not be deleted). Starting it now.");
            bool started = await StepAsync(job, compose.Start(BffService));
            ForgetJournal(job);

            if (!started)
            {
                job.Append(OutputStream.Stderr, $"{BffService} may still be stopped; an Up starts it.");
            }

            job.MarkExited(started ? 0 : 1);
        }
        catch (Exception ex)
        {
            job.Append(OutputStream.Stderr, $"{BffService} could not be started: {ex.Message}");
            job.MarkExited(-1);
        }
    }

    /// <summary>The start has run, so the journal goes; one that stays costs the next host start a start.</summary>
    private void ForgetJournal(Job job)
    {
        if (journal.TryDelete() is { } error)
        {
            job.Append(
                OutputStream.Stderr,
                $"{error} The next host start runs start {BffService} again, which leaves a running BFF as it is.");
        }
    }

    /// <summary>
    /// The tool as run-locally.md runs it, from the backend clone, with the connections it reads from its environment.
    /// </summary>
    public static ProcessSpec ReplaySpec(bool reset, RepoPaths paths, AdminOptions options) => new(
        "dotnet",
        reset ? ["run", "--project", "tools/bff-replay", "--", "--reset"] : ["run", "--project", "tools/bff-replay"],
        paths.BackendDir)
    {
        Environment = BffReplayConnections.For(options),
        Secrets = BffReplayConnections.Secrets(options),
    };

    /// <summary>
    /// The tool's step, for a rebuild and a repair alike. The marker goes before the start can throw, so the step strip
    /// fails the tool's own step and not the one before it, or none.
    /// </summary>
    private async Task<bool> ReplayAsync(Job job, bool reset)
    {
        ProcessSpec replay = ReplaySpec(reset, paths, options.Value);
        job.Append(OutputStream.Stdout, $"$ {replay.CommandLine}");

        try
        {
            return await FollowAsync(job, runner.StopAfter(runner.Start(replay), ReplayCap, time));
        }
        catch (Exception ex)
        {
            // Anything the runner or the follow throws is the tool not finishing, and once a rebuild has stopped the
            // BFF must not skip its start. -1 is what IProcessRunner reports for a process that cannot start.
            job.Append(OutputStream.Stderr, $"The tool could not run: {ex.Message}");
            job.Append(OutputStream.Stderr, $"{replay.CommandLine} exited with -1.");

            return false;
        }
    }

    /// <summary>Copies a step's lines into the job as they arrive; a step that fails ends the run there.</summary>
    private static Task<bool> StepAsync(Job job, Job step)
    {
        job.Append(OutputStream.Stdout, $"$ {step.Spec.CommandLine}");

        return FollowAsync(job, step);
    }

    /// <summary>The rest of <see cref="StepAsync"/>, once the step's marker line is written.</summary>
    private static async Task<bool> FollowAsync(Job job, Job step)
    {
        await foreach (OutputLine line in step.FollowToEnd(CancellationToken.None))
        {
            job.Append(line.Stream, line.Text);
        }

        int exitCode = await step.Completion;

        if (exitCode != 0)
        {
            job.Append(OutputStream.Stderr, $"{step.Spec.CommandLine} exited with {exitCode}.");
        }

        return exitCode == 0;
    }

    /// <summary>
    /// Reads the queues until every one is empty or the cap runs out. Neither outcome fails the run: the tool
    /// succeeded, and a queue still draining or a broker that did not answer is a state to watch on the Broker screen,
    /// which the line says.
    /// </summary>
    private async Task WatchDrainAsync(Job job)
    {
        DateTimeOffset deadline = time.GetUtcNow() + DrainCap;
        string watched = string.Join(", ", PlatformQueues.BffProjections);

        while (true)
        {
            QueuesView view = await broker.QueuesAsync(CancellationToken.None);

            if (!view.Reachable)
            {
                job.Append(
                    OutputStream.Stderr,
                    $"{watched}: the broker did not answer ({view.Error}); watch the Broker screen.");
                return;
            }

            (string Name, BrokerQueue? Queue)[] read =
            [
                .. PlatformQueues.BffProjections.Select(
                    name => (name, view.Queues.FirstOrDefault(q => q.Name == name))),
            ];
            string[] undeclared = [.. read.Where(r => r.Queue is null).Select(r => r.Name)];

            if (undeclared.Length > 0)
            {
                string missing = string.Join(", ", undeclared);
                job.Append(OutputStream.Stderr, $"{missing}: queue not declared; watch the Broker screen.");
                return;
            }

            // One listing holds all of them, so none is called drained on a depth read before another's.
            string holding =
                string.Join(", ", read.Where(r => r.Queue!.Messages is not 0).Select(r => Depth(r.Queue!)));

            if (holding.Length == 0)
            {
                job.Append(OutputStream.Stdout, $"{watched}: 0 messages (drained). Trust the projection now.");
                return;
            }

            if (time.GetUtcNow() >= deadline)
            {
                job.Append(
                    OutputStream.Stderr,
                    $"{holding} still waiting after {DrainCap.TotalSeconds:0} s; watch the Broker screen "
                    + $"and trust the projection once {watched} are all empty.");
                return;
            }

            // The delay starts before the line is written, so anything that reads the line sees a wait already under way.
            Task interval = Task.Delay(DrainInterval, time);
            job.Append(OutputStream.Stdout, $"{holding} waiting");
            await interval;
        }
    }

    private static string Depth(BrokerQueue queue)
    {
        string depth = queue.Messages is { } waiting
            ? waiting.ToString(CultureInfo.InvariantCulture)
            : "an unknown number of";

        return $"{queue.Name}: {depth} message(s)";
    }
}
