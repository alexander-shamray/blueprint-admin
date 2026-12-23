using System.Diagnostics;
using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Security;

/// <summary>
/// The guard on a test project made here that names it nowhere: whatever fails that project's run came to it from the
/// shared build files alone.
/// </summary>
[Collection<Alone>]
public sealed class LoopbackListenerGuardTests
{
    /// <summary>Apart from the parallel tests: a build beside them loads the ones that time a process.</summary>
    [CollectionDefinition(DisableParallelization = true)]
    public sealed class Alone;

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="xunit.v3" />
          </ItemGroup>
        </Project>
        """;

    // On Windows the socket is bound and never listens: the firewall asks its question at the listen, and this test
    // must not raise the prompt the guard is there to prevent.
    private const string Source = """
        using System.Net;
        using System.Net.Sockets;
        using Xunit;

        namespace Fresh;

        public sealed class Listening
        {
            [Fact]
            public void Opens()
            {
                IPAddress address = IPAddress.Parse(Environment.GetEnvironmentVariable("FRESH_ADDRESS")!);
                using Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(address, 0));

                if (!OperatingSystem.IsWindows())
                {
                    socket.Listen();
                }
            }
        }
        """;

    [Fact]
    public async Task A_new_test_project_that_listens_beyond_loopback_fails_its_run_naming_the_address()
    {
        string root = RepoRoot.Find(AppContext.BaseDirectory).ShouldNotBeNull();
        string directory = Path.Combine(root, "artifacts", "fresh", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        try
        {
            string project = Path.Combine(directory, "Fresh.csproj");
            await File.WriteAllTextAsync(project, Project, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "Listening.cs"),
                Source.ReplaceLineEndings("\r\n"),
                TestContext.Current.CancellationToken);

            // No build server may outlive the build: one would hold the redirected output open.
            string output = Path.Combine(directory, "out");
            (int built, string log) = await RunAsync(
                directory,
                "",
                "build",
                project,
                "-nodeReuse:false",
                "-p:UseSharedCompilation=false",
                "-p:NuGetAudit=false",
                $"-p:ArtifactsPath={output}");
            built.ShouldBe(0, log);
            string assembly = Directory
                .GetFiles(Path.Combine(output, "bin"), "Fresh.dll", SearchOption.AllDirectories)
                .ShouldHaveSingleItem();

            (int loopback, string quiet) = await RunAsync(directory, "127.0.0.1", assembly);
            loopback.ShouldBe(0, quiet);

            foreach ((string address, string named) in new[] { ("0.0.0.0", "0.0.0.0:0"), ("::", "[::]:0") })
            {
                (int wide, string said) = await RunAsync(directory, address, assembly);
                wide.ShouldNotBe(0, said);
                said.ShouldContain($"{named} in Fresh.Listening.Opens");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(
        string directory,
        string address,
        params string[] arguments)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", arguments)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["FRESH_ADDRESS"] = address;

        // What `dotnet test` set for this run is not the new project's.
        foreach (string name in start.Environment.Keys.Where(IsOfThisRun).ToArray())
        {
            start.Environment.Remove(name);
        }

        using Process process = Process.Start(start).ShouldNotBeNull();
        using CancellationTokenSource limit =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(5));

        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(limit.Token);
            Task<string> error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);

            return (process.ExitCode, await output + await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static bool IsOfThisRun(string name) =>
        name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("TESTINGPLATFORM", StringComparison.OrdinalIgnoreCase);
}
