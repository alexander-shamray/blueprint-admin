using Admin.Host.Broker;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Broker;

public sealed class DeadLetterPasswordReconcilerTests : IAsyncDisposable
{
    private static readonly RepoPaths Paths =
        new("/repo/backend", "/repo/frontend", "/repo/backend/deploy/compose/docker-compose.yml");

    private static readonly string ClearPassword =
        $"compose -f {Paths.ComposeFile} exec -T rabbitmq rabbitmqctl clear_password dead-letter-operator";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessRunner runner;
    private readonly DeadLetterService service;

    public DeadLetterPasswordReconcilerTests()
    {
        JobRegistry registry = new(time);
        runner = new FakeProcessRunner(registry);
        string recordDir = Path.Combine(Path.GetTempPath(), $"dead-letter-reconciler-{Guid.NewGuid():N}");
        ComposeService compose = new(runner, Paths, time);
        service = new DeadLetterService(compose, runner, registry, Paths, recordDir, time);
    }

    public ValueTask DisposeAsync() => runner.DisposeAsync();

    private DeadLetterPasswordReconciler Reconciler(bool fakePlatform) =>
        new(
            service,
            Options.Create(new AdminOptions { FakePlatform = fakePlatform }),
            NullLogger<DeadLetterPasswordReconciler>.Instance);

    [Fact]
    public async Task A_start_clears_the_operators_password()
    {
        runner.On("docker", ClearPassword, 0, "Clearing password");
        DeadLetterPasswordReconciler reconciler = Reconciler(fakePlatform: false);

        await reconciler.StartAsync(TestContext.Current.CancellationToken);
        await reconciler.Clearing.ShouldNotBeNull();

        ProcessSpec clear = runner.Started.ShouldHaveSingleItem();
        string.Join(' ', clear.Arguments).ShouldEndWith("clear_password dead-letter-operator");
    }

    [Fact]
    public async Task A_broker_that_refuses_the_clear_at_start_does_not_fail_the_start()
    {
        runner.OnFailing("docker", ClearPassword, 1, "Error: unable to perform an operation on node 'rabbit@rabbitmq'");
        DeadLetterPasswordReconciler reconciler = Reconciler(fakePlatform: false);

        await reconciler.StartAsync(TestContext.Current.CancellationToken);

        await Should.NotThrowAsync(reconciler.Clearing.ShouldNotBeNull());
        runner.Started.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_stop_waits_for_a_clear_still_running()
    {
        runner.OnLongRunning("docker", ClearPassword);
        DeadLetterPasswordReconciler reconciler = Reconciler(fakePlatform: false);
        await reconciler.StartAsync(TestContext.Current.CancellationToken);
        while (runner.LastStarted is null)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Task stopping = reconciler.StopAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        stopping.IsCompleted.ShouldBeFalse();

        await runner.StopAsync(runner.LastStarted, TestContext.Current.CancellationToken);
        await stopping.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_stop_past_its_shutdown_timeout_leaves_the_clear_without_throwing()
    {
        runner.OnLongRunning("docker", ClearPassword);
        DeadLetterPasswordReconciler reconciler = Reconciler(fakePlatform: false);
        await reconciler.StartAsync(TestContext.Current.CancellationToken);

        await Should.NotThrowAsync(reconciler.StopAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task FakePlatform_clears_nothing_at_start()
    {
        DeadLetterPasswordReconciler reconciler = Reconciler(fakePlatform: true);

        await reconciler.StartAsync(TestContext.Current.CancellationToken);

        reconciler.Clearing.ShouldBeNull();
        runner.Started.ShouldBeEmpty();
    }
}
