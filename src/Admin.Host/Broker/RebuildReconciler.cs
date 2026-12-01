namespace Admin.Host.Broker;

/// <summary>
/// Starts, at host start, the <c>web-bff</c> a projection rebuild left stopped (spec §5.5), as
/// <see cref="Stack.LeaseReconciler"/> restores a lease: in the background, and again every <see cref="RetryAfter"/>
/// while another <see cref="Compose.ComposeGate"/> job, such as a lease restore, holds the gate.
/// </summary>
public sealed partial class RebuildReconciler(
    ProjectionRebuildService rebuild,
    TimeProvider time,
    ILogger<RebuildReconciler> logger) : BackgroundService
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start: the claim and the start's first lines run on a pool thread.
        await Task.Yield();

        try
        {
            while (rebuild.Reconcile() is { } claim)
            {
                if (claim.Kind == ProjectionRebuildService.RestartKind)
                {
                    Restarting(logger, ProjectionRebuildService.BffService, claim.Job.Id);
                    return;
                }

                GateHeld(logger, claim.Kind, claim.Job.Id, RetryAfter.TotalSeconds);
                await Task.Delay(RetryAfter, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the journal stays for the next start.
        }
        catch (Exception ex)
        {
            ReconcileFailed(logger, ex);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "A projection rebuild left {Service} stopped with no start after it; the host is starting it "
            + "(job {JobId}).")]
    private static partial void Restarting(ILogger logger, string service, string jobId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "A {Kind} (job {JobId}) holds the Compose gate, so web-bff is started once it ends; "
            + "trying again in {Seconds} s.")]
    private static partial void GateHeld(ILogger logger, string kind, string jobId, double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "The rebuild journal could not be reconciled at start.")]
    private static partial void ReconcileFailed(ILogger logger, Exception exception);
}
