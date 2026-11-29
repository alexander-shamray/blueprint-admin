namespace Admin.Host.Jobs;

/// <summary>
/// A bound on a command the console starts and then waits for (spec §5.2). A step runner follows its child to the end, and a
/// <see cref="Compose.ComposeGate"/> claim is held while its job runs, so a child that never exits would hold both for the
/// life of the host, with no stop to reach it. This stops the child at its cap, with a line saying so, and the stop's own
/// bound (<see cref="IProcessRunner.StopAsync"/>) ends the job, so every wait on it ends too.
/// </summary>
public static class JobCap
{
    /// <summary>Arms the cap on <paramref name="job"/> and returns it, for a start that hands the job straight on.</summary>
    public static Job StopAfter(this IProcessRunner runner, Job job, TimeSpan cap, TimeProvider time)
    {
        _ = StopWhenLateAsync(runner, job, cap, time);

        return job;
    }

    private static async Task StopWhenLateAsync(IProcessRunner runner, Job job, TimeSpan cap, TimeProvider time)
    {
        try
        {
            await job.Completion.WaitAsync(cap, time);
        }
        catch (TimeoutException)
        {
            job.Append(OutputStream.Stderr, $"{job.Spec.CommandLine} did not finish within {cap.TotalSeconds:0} s, so it is stopped.");
            await runner.StopAsync(job, CancellationToken.None);
        }
    }
}
