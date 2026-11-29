using Admin.Host.Config;
using Microsoft.Extensions.Options;

namespace Admin.Host.Broker;

/// <summary>
/// Clears, at host start, the dead-letter operator's password a host that died mid-run left set (spec §5.5). The
/// clear is idempotent and the account ships with none, so it runs at every start with no journal, in the background,
/// and a failure is logged. FakePlatform has no broker a previous host could leave a password on, so it clears nothing.
/// </summary>
public sealed partial class DeadLetterPasswordReconciler(
    DeadLetterService deadLetters,
    IOptions<AdminOptions> options,
    ILogger<DeadLetterPasswordReconciler> logger) : IHostedService
{
    /// <summary>The background clear this start began; null under FakePlatform. Tests await it.</summary>
    internal Task? Clearing { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.FakePlatform)
        {
            Clearing = Task.Run(ClearAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits, up to the host's shutdown timeout, for a clear still running, so the host never ends its child
    /// mid-write or logs the result into a logger already disposed.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Clearing is { } clearing)
        {
            await clearing.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ClearAsync()
    {
        try
        {
            if ((await deadLetters.ClearAtStartAsync())?.Error is { } error)
            {
                ClearFailed(logger, error, string.Join(' ', DeadLetterService.ClearPasswordArguments));
            }
        }
        catch (Exception ex)
        {
            ClearThrew(logger, ex);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The dead-letter operator's password could not be cleared at start ({Error}); if a previous host "
            + "left it set, it still is, so clear it with: docker compose exec rabbitmq {Command}")]
    private static partial void ClearFailed(ILogger logger, string error, string command);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The dead-letter operator's password could not be cleared at start.")]
    private static partial void ClearThrew(ILogger logger, Exception exception);
}
