using System.Runtime.CompilerServices;

namespace Admin.Host.Jobs;

/// <summary>
/// An event stream that ends when the host starts to stop. Kestrel waits for every open response before the host
/// goes on to kill its children, so a stream that watched only its own request would hold a Ctrl+C for the whole
/// shutdown timeout while a page is open.
/// </summary>
internal static class StoppingStream
{
    public static async IAsyncEnumerable<T> Until<T>(
        Func<CancellationToken, IAsyncEnumerable<T>> source,
        CancellationToken stopping,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            stopping);
        await using IAsyncEnumerator<T> items = source(either.Token).GetAsyncEnumerator(either.Token);

        while (true)
        {
            try
            {
                if (!await items.MoveNextAsync())
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // The end of the response, not a fault: the browser reconnects, to a host that is gone or back.
                break;
            }

            yield return items.Current;
        }
    }
}
