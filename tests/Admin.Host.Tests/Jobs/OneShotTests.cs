using Admin.Host.Compose;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Jobs;

public sealed class OneShotTests
{
    [Theory]
    [InlineData("powershell", "The term 'k6' is not recognized.")]
    [InlineData("docker", "    + FullyQualifiedErrorId : CommandNotFoundException")]
    public async Task A_failure_is_told_by_the_line_the_program_puts_its_cause_on(string program, string expected)
    {
        FakeTimeProvider time = new();
        JobRegistry registry = new(time);
        await using FakeProcessRunner runner = new(registry);
        Job job = registry.Create(new ProcessSpec(program, [], "/"));
        job.Append(OutputStream.Stderr, "");
        job.Append(OutputStream.Stderr, "The term 'k6' is not recognized.");
        job.Append(OutputStream.Stderr, "At line:1 char:1");
        job.Append(OutputStream.Stderr, "    + FullyQualifiedErrorId : CommandNotFoundException");
        job.MarkExited(1);

        CommandOutput output = await OneShot.CompleteAsync(
            runner,
            job,
            program,
            time,
            TestContext.Current.CancellationToken);

        output.Error.ShouldBe(expected);
    }
}
