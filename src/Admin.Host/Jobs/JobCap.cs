using System.Globalization;

namespace Admin.Host.Jobs;

/// <summary>
/// A bound on a command the console waits for (spec §5.2): a child that never exits would hold its step runner, and
/// the <see cref="Compose.ComposeGate"/> claim its job keeps, until the host restarts. Past the cap it is stopped, with
/// a line saying so, and <see cref="IProcessRunner.StopAsync"/>'s own bound ends the job and every wait on it.
/// </summary>
public static class JobCap
{
    /// <summary>Arms the cap on <paramref name="job"/> and returns it, for a start that hands the job on.</summary>
    public static Job StopAfter(this IProcessRunner runner, Job job, TimeSpan cap, TimeProvider time)
    {
        _ = StopWhenLateAsync(runner, job, cap, time);

        return job;
    }

    /// <summary>How the line a command stopped at its cap ends, after the command line.</summary>
    public static string Stopped(TimeSpan cap) =>
        $"did not finish within {cap.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s, so it is stopped.";

    private static async Task StopWhenLateAsync(IProcessRunner runner, Job job, TimeSpan cap, TimeProvider time)
    {
        try
        {
            await job.Completion.WaitAsync(cap, time);
        }
        catch (TimeoutException)
        {
            job.Append(OutputStream.Stderr, $"{job.Spec.CommandLine} {Stopped(cap)}");
            await runner.StopAsync(job, CancellationToken.None);
        }
    }
}
