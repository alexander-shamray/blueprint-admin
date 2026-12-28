using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Jobs;

namespace Admin.Host.Stack;

/// <summary>
/// "Back to a known state" as one job: <c>down -v</c>, then <c>up -d --wait</c>, then the Stack screen's
/// readiness probe until every platform surface answers or the cap runs out (spec §5.3). The two Compose
/// steps are commands <see cref="ComposeService"/> already runs and the wait is the probe GET /api/stack
/// already makes, so nothing here is a line run-locally.md lacks; the reset job owns no process and carries
/// its steps' output, in order, under one id.
/// </summary>
public sealed class ResetService(
    ComposeService compose,
    ComposeGate composeGate,
    Func<CancellationToken, Task<IReadOnlyList<Reachability>>> probe,
    JobRegistry registry,
    RepoPaths paths,
    TimeProvider time)
{
    public static readonly TimeSpan ReadinessInterval = TimeSpan.FromSeconds(3);

    public static readonly TimeSpan ReadinessCap = TimeSpan.FromMinutes(2);

    /// <summary>The reference client is not part of the backend a reset brings back, so it is not waited for.</summary>
    private const string Client = "client";

    /// <summary>The step with no command of its own, so no <c>$</c> line: the reset writes its marker, the one line of its own.</summary>
    private const string ReadinessStep = "readiness";

    /// <summary>How a reset is named in a refusal, and the kind <see cref="Claim.Answer"/> is asked for.</summary>
    public const string Kind = "reset";

    /// <summary>
    /// Starts a reset under <see cref="ComposeGate"/>, or returns the job still running there: two resets at once would
    /// race each other's down and up, and a reset beside an Up, a Down or a projection rebuild would race theirs.
    /// </summary>
    public Claim Start() => composeGate.Claim(
        Kind,
        () =>
        {
            Job reset = registry.Create(new ProcessSpec(
                "reset",
                ["down -v", "up -d --wait", ReadinessStep],
                paths.BackendDir)
            {
                Steps = ["down -v", "up -d --wait", ReadinessStep],
            });
            _ = Task.Run(() => RunAsync(reset));

            return reset;
        });

    private async Task RunAsync(Job reset)
    {
        try
        {
            bool ready = await StepAsync(reset, compose.Down(wipeVolumes: true))
                && await StepAsync(reset, compose.Up())
                && await WaitForReadinessAsync(reset);

            reset.MarkExited(ready ? 0 : 1);
        }
        catch (Exception ex)
        {
            reset.Append(OutputStream.Stderr, $"reset failed: {ex.Message}");
            reset.MarkExited(-1);
        }
    }

    /// <summary>Copies a step's lines into the reset job as they arrive; a step that fails ends the reset there.</summary>
    private static async Task<bool> StepAsync(Job reset, Job step)
    {
        reset.Append(OutputStream.Stdout, $"$ {step.Spec.CommandLine}");

        await foreach (OutputLine line in step.FollowToEnd(CancellationToken.None))
        {
            reset.Append(line.Stream, line.Text);
        }

        int exitCode = await step.Completion;

        if (exitCode != 0)
        {
            reset.Append(OutputStream.Stderr, $"{step.Spec.CommandLine} exited with {exitCode}; the reset stops here.");
        }

        return exitCode == 0;
    }

    private async Task<bool> WaitForReadinessAsync(Job reset)
    {
        // The cap is written here, once, so the Job output counts down to it without restating the value.
        reset.Append(OutputStream.Stdout, $"== {ReadinessStep}: up to {ReadinessCap.TotalSeconds:0} s");
        DateTimeOffset deadline = time.GetUtcNow() + ReadinessCap;
        bool listed = false;

        while (true)
        {
            IReadOnlyList<Reachability> surfaces = [.. (await probe(CancellationToken.None)).Where(r => r.Name != Client)];
            string[] waiting = [.. surfaces.Where(r => !r.Up).Select(r => r.Name)];

            if (waiting.Length == 0)
            {
                reset.Append(OutputStream.Stdout, $"ready: {string.Join(", ", surfaces.Select(r => r.Name))}");
                return true;
            }

            // A poll names only what has not answered, so every surface the wait judges is written once, before the
            // first: the Job output's checklist counts from it, the ones up at the first probe included.
            if (!listed)
            {
                reset.Append(OutputStream.Stdout, $"surfaces: {string.Join(", ", surfaces.Select(r => r.Name))}");
                listed = true;
            }

            if (time.GetUtcNow() >= deadline)
            {
                reset.Append(
                    OutputStream.Stderr,
                    $"not ready after {ReadinessCap.TotalSeconds:0} s: {string.Join(", ", waiting)}");
                return false;
            }

            // The delay starts before the line is written, so anything that reads the line sees a wait already under way.
            Task interval = Task.Delay(ReadinessInterval, time);
            reset.Append(OutputStream.Stdout, $"waiting for: {string.Join(", ", waiting)}");
            await interval;
        }
    }
}
