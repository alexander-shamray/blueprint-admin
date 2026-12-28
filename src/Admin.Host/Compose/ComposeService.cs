using System.Collections.Immutable;
using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Identity;
using Admin.Host.Jobs;

namespace Admin.Host.Compose;

/// <summary>
/// Every Compose command the console runs, built from <see cref="RepoPaths"/> and run in the backend clone: the exact
/// lines run-locally.md gives, each with a loaded manifest's Compose files in its <c>-f</c> list (<see cref="Files"/>).
/// </summary>
public sealed class ComposeService(
    IProcessRunner runner,
    RepoPaths paths,
    TimeProvider time,
    StackServices? stack = null,
    TokenService? tokens = null)
{
    private readonly ImmutableArray<string> files = Files(paths, stack ?? StackServices.Platform);

    /// <summary>
    /// The <c>-f</c> list every line starts with: the platform's file, then each Compose file a loaded manifest
    /// names, in its order (adopter manifest design §4.5). The only part of a command line a manifest changes.
    /// </summary>
    public static ImmutableArray<string> Files(RepoPaths paths, StackServices stack) =>
        ["-f", paths.ComposeFile, .. stack.Manifest.ComposeFiles.SelectMany(file => (string[])["-f", file])];

    /// <summary>
    /// Compose's output as one JSON object per line, which names the image each layer belongs to and the layer's size: what
    /// the Job output's per-image pull progress reads, and what Compose's plain lines leave out. A flag on how Compose
    /// reports, not on what it does, so the line is still run-locally.md's.
    /// </summary>
    internal static readonly ImmutableArray<string> Progress = ["--progress", "json"];

    /// <summary>
    /// How long an <c>up -d --wait</c> may run before it is stopped (<see cref="JobCap"/>): a first up pulls every
    /// image and waits for every health check, which legitimately takes minutes.
    /// </summary>
    public static readonly TimeSpan UpCap = TimeSpan.FromMinutes(30);

    /// <summary>How long a down, a stop or a start may run before it is stopped (<see cref="JobCap"/>).</summary>
    public static readonly TimeSpan CommandCap = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The lines the model's read keeps. Compose prints the model over many lines a service, so the platform's with a
    /// manifest's files after it is longer than a job's default ring.
    /// </summary>
    internal const int ConfigCapacity = 50_000;

    public Job Up() => MayReplaceKeycloak(Capped(Run([.. Progress, "up", "-d", "--wait"]), UpCap));

    public Job Down(bool wipeVolumes) =>
        MayReplaceKeycloak(Capped(wipeVolumes ? Run("down", "-v") : Run("down"), CommandCap));

    /// <summary>One service stopped, as the projection rebuild needs the BFF's consumption stopped (run-locally.md).</summary>
    public Job Stop(string service) => Capped(Run("stop", service), CommandCap);

    public Job Start(string service) => Capped(Run("start", service), CommandCap);

    /// <summary>
    /// The backend's override that cuts the saga's waits to seconds (ADR-128), a sibling of the Compose file. It belongs to the
    /// full-stack <c>up</c> only (run-locally.md), and it is only ever added to a recreate of Ordering by a Scenario's
    /// lease, last, after any manifest's files, so the waits it sets are the ones Ordering runs with.
    /// </summary>
    internal const string ShortTimeoutsFileName = "docker-compose.short-timeouts.yml";

    /// <summary>
    /// One service recreated alone, as run-locally.md's "Restoring one service, and changing the saga's waits" gives it:
    /// <c>up -d --no-deps</c> for the named service, with the short-timeouts file added to the <c>-f</c> list or not. Compose
    /// starts a stopped container and recreates one whose environment differs, so the same line without the override
    /// restores either change. <c>--wait</c> is added, so the job ends when the service is healthy.
    /// </summary>
    public Job Recreate(string service, bool shortTimeouts) =>
        shortTimeouts
            ? runner.Start(new ProcessSpec(
                "docker",
                [
                    "compose",
                    .. files,
                    "-f",
                    ShortTimeoutsFile(paths.ComposeFile),
                    "up",
                    "-d",
                    "--no-deps",
                    "--wait",
                    service,
                ],
                paths.BackendDir))
            : Run("up", "-d", "--no-deps", "--wait", service);

    /// <summary>Ends a command still running, so a restore never runs beside the command it undoes (a lease's apply that timed out).</summary>
    public Task AbandonAsync(Job job) => runner.StopAsync(job, CancellationToken.None);

    /// <summary>The override beside <paramref name="composeFile"/>, spelt with the separators that path uses.</summary>
    internal static string ShortTimeoutsFile(string composeFile) =>
        composeFile[..(composeFile.LastIndexOfAny(['/', '\\']) + 1)] + ShortTimeoutsFileName;

    public Job FollowLogs(IReadOnlyList<string> services) => Run(["logs", "-f", "--tail", "200", .. services]);

    public Job Exec(string service, params string[] args) => Read(["exec", "-T", service, .. args]);

    public Task<CommandOutput> ExecAsync(string service, string[] args, CancellationToken cancellationToken) =>
        CompleteAsync(Exec(service, args), $"docker compose exec {service}", cancellationToken);

    /// <summary>
    /// An exec the operator caused, not a read a screen polls: listed, so the job list and the transcript keep it.
    /// <paramref name="standardInput"/> reaches it on <c>-T</c>'s stdin (<see cref="ProcessSpec.StandardInput"/>).
    /// </summary>
    public Task<CommandOutput> ExecListedAsync(
        string service,
        string[] args,
        string? standardInput,
        CancellationToken cancellationToken) =>
        CompleteAsync(
            runner.Start(Spec(["exec", "-T", service, .. args]) with { StandardInput = standardInput }),
            $"docker compose exec {service}",
            cancellationToken);

    /// <summary>The resolved Compose model, which owns every published port and service environment.</summary>
    public Task<CommandOutput> ConfigAsync(CancellationToken cancellationToken) =>
        CompleteAsync(
            runner.Start(Spec(["config", "--format", "json"]) with { Listed = false, OutputCapacity = ConfigCapacity }),
            "docker compose config",
            cancellationToken);

    /// <summary>Each container's image and when it was built.</summary>
    public Task<CommandOutput> ImagesAsync(CancellationToken cancellationToken) =>
        CompleteAsync(Read("images", "--format", "json"), "docker compose images", cancellationToken);

    public async Task<ComposeStatus> PsAsync(CancellationToken cancellationToken)
    {
        CommandOutput output = await CompleteAsync(
            Read("ps", "-a", "--format", "json"),
            "docker compose ps",
            cancellationToken);

        if (output.Error is not null)
        {
            return ComposeStatus.Unreachable(output.Error);
        }

        try
        {
            return ComposeStatus.Up(ComposePsParser.Parse(output.Stdout));
        }
        catch (JsonException ex)
        {
            return ComposeStatus.Unreachable($"docker compose ps output could not be parsed: {ex.Message}");
        }
    }

    private Task<CommandOutput> CompleteAsync(Job job, string name, CancellationToken cancellationToken) =>
        OneShot.CompleteAsync(runner, job, name, time, cancellationToken);

    private Job Run(params string[] args) => runner.Start(Spec(args));

    /// <summary>
    /// A command a ComposeGate claim or a step runner waits for, stopped at <paramref name="cap"/>: one that never
    /// exits would otherwise hold the gate until the host restarts.
    /// </summary>
    private Job Capped(Job job, TimeSpan cap) => runner.StopAfter(job, cap, time);

    /// <summary>A command that may leave another Keycloak than the one that signed the tokens held.</summary>
    private Job MayReplaceKeycloak(Job job) => tokens?.ForgetAfter(job) ?? job;

    /// <summary>
    /// A read: its output reaches a screen only as the view the caller parses, never by job id, so the registry
    /// does not keep it (<see cref="ProcessSpec.Listed"/>).
    /// </summary>
    private Job Read(params string[] args) => runner.Start(Spec(args) with { Listed = false });

    private ProcessSpec Spec(string[] args) => new("docker", ["compose", .. files, .. args], paths.BackendDir);
}
