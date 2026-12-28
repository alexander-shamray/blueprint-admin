using Admin.Host.Jobs;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Jobs;

public sealed class StoppingStreamTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_stream_of_a_job_that_still_runs_ends_when_the_host_stops()
    {
        ProcessSpec spec = new("docker", ["compose", "logs"], "/tmp");
        Job job = new JobRegistry(new FakeTimeProvider()).Create(spec);
        job.Append(OutputStream.Stdout, "one line");
        using CancellationTokenSource stopping = new();
        int seen = 0;

        await foreach (OutputLine _ in StoppingStream.Until(token => job.Follow(-1, token), stopping.Token, Token))
        {
            seen++;
            await stopping.CancelAsync();
        }

        seen.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_that_goes_away_is_still_a_cancellation()
    {
        ProcessSpec spec = new("docker", ["compose", "logs"], "/tmp");
        Job job = new JobRegistry(new FakeTimeProvider()).Create(spec);
        using CancellationTokenSource request = new();
        await using IAsyncEnumerator<OutputLine> items =
            StoppingStream.Until(token => job.Follow(-1, token), CancellationToken.None, request.Token)
                .GetAsyncEnumerator(Token);
        ValueTask<bool> next = items.MoveNextAsync();

        await request.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(async () => await next);
    }
}
