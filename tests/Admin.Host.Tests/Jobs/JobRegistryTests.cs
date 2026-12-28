using Admin.Host.Jobs;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Jobs;

public sealed class JobRegistryTests
{
    private static readonly ProcessSpec Spec = new("docker", ["compose", "ps"], "/tmp");

    [Fact]
    public void Create_registers_a_running_job_with_a_unique_id()
    {
        JobRegistry registry = new(new FakeTimeProvider());

        Job first = registry.Create(Spec);
        Job second = registry.Create(Spec);

        first.Id.ShouldNotBe(second.Id);
        first.Status.State.ShouldBe(JobState.Running);
        registry.Find(first.Id).ShouldBeSameAs(first);
        registry.All().Count.ShouldBe(2);
    }

    [Fact]
    public void Find_returns_null_for_an_unknown_id()
    {
        JobRegistry registry = new(new FakeTimeProvider());

        registry.Find("nope").ShouldBeNull();
    }

    [Fact]
    public void Exited_jobs_beyond_the_keep_limit_are_dropped_oldest_first()
    {
        FakeTimeProvider time = new();
        JobRegistry registry = new(time);
        List<Job> jobs = [];

        for (int i = 0; i < JobRegistry.KeepExited + 2; i++)
        {
            Job job = registry.Create(Spec);
            job.MarkExited(0);
            jobs.Add(job);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Job running = registry.Create(Spec);

        registry.Find(jobs[0].Id).ShouldBeNull();
        registry.Find(jobs[1].Id).ShouldBeNull();
        registry.Find(jobs[2].Id).ShouldNotBeNull();
        registry.Find(running.Id).ShouldNotBeNull();
        registry.All().Count.ShouldBe(JobRegistry.KeepExited + 1);
    }

    [Fact]
    public void A_long_run_that_exits_last_outlives_the_short_ones_started_after_it()
    {
        FakeTimeProvider time = new();
        JobRegistry registry = new(time);
        Job longRun = registry.Create(Spec);
        List<Job> shortRuns = [];

        for (int i = 0; i < JobRegistry.KeepExited; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            Job job = registry.Create(Spec);
            job.MarkExited(0);
            shortRuns.Add(job);
        }

        time.Advance(TimeSpan.FromSeconds(1));
        longRun.MarkExited(1);
        registry.Create(Spec);

        registry.Find(longRun.Id).ShouldBeSameAs(longRun);
        registry.Find(shortRuns[0].Id).ShouldBeNull();
        registry.Find(shortRuns[1].Id).ShouldNotBeNull();
    }

    [Fact]
    public async Task Exited_jobs_are_trimmed_when_they_exit_without_another_create()
    {
        FakeTimeProvider time = new();
        JobRegistry registry = new(time);
        List<Job> jobs = [];

        for (int i = 0; i < JobRegistry.KeepExited + 2; i++)
        {
            jobs.Add(registry.Create(Spec));
            time.Advance(TimeSpan.FromSeconds(1));
        }

        foreach (Job job in jobs)
        {
            job.MarkExited(0);
        }

        // The trim runs as a continuation of each job's completion, off this thread.
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (registry.All().Count > JobRegistry.KeepExited && !timeout.IsCancellationRequested)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        registry.All().Count.ShouldBe(JobRegistry.KeepExited);
        registry.Find(jobs[0].Id).ShouldBeNull();
        registry.Find(jobs[1].Id).ShouldBeNull();
        registry.Find(jobs[2].Id).ShouldNotBeNull();
    }

    [Fact]
    public void An_unlisted_job_is_not_kept_and_does_not_count_against_the_keep_limit()
    {
        FakeTimeProvider time = new();
        JobRegistry registry = new(time);
        Job kept = registry.Create(Spec);
        kept.MarkExited(1);

        for (int i = 0; i < JobRegistry.KeepExited + 1; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            Job read = registry.Create(Spec with { Listed = false });
            read.MarkExited(0);

            registry.Find(read.Id).ShouldBeNull();
        }

        registry.Find(kept.Id).ShouldBeSameAs(kept);
        registry.All().ShouldHaveSingleItem().ShouldBeSameAs(kept);
    }
}
