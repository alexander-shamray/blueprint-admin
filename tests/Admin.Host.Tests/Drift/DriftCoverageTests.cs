using Shouldly;

namespace Admin.Host.Tests.Drift;

/// <summary>
/// The gate's own coverage, and it needs no clone: its subject is what the gate is looking at, not
/// what it found. Every source file that cites blueprint-backend is either a copied fact with a drift
/// check here or is listed as citing without copying, with the reason. A new citation with neither
/// fails the build, which is how a copied fact stops arriving unchecked.
/// </summary>
public sealed class DriftCoverageTests
{
    private const string Citation = "blueprint-backend";

    /// <summary>Each file that copies a backend fact, and the drift check that reads it there.</summary>
    private static readonly Dictionary<string, Type> Checked = new(StringComparer.Ordinal)
    {
        ["src/Admin.Host/Api/CorrelationId.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Api/CuratedOperations.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Fakes/FakeGateway.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Api/GatewayRoutes.cs"] = typeof(GatewayDriftTests),
        ["src/Admin.Host/Broker/BffReplayConnections.cs"] = typeof(ReplayDriftTests),
        ["src/Admin.Host/Broker/BrokerService.cs"] = typeof(ComposeDriftTests),
        ["src/Admin.Host/Broker/ProjectionRebuildService.cs"] = typeof(ReplayDriftTests),
        ["src/Admin.Host/Broker/ParkedQueues.cs"] = typeof(QueueDriftTests),
        ["src/Admin.Host/Broker/DeadLetterContracts.cs"] = typeof(DeadLetterDriftTests),
        ["src/Admin.Host/Broker/DeadLetterService.cs"] = typeof(DeadLetterDriftTests),
        ["src/Admin.Host/Fakes/DeadLetterRecordings.cs"] = typeof(DeadLetterDriftTests),
        ["src/Admin.Web/src/app/features/broker/widgets/dead-letter-results.ts"] = typeof(DeadLetterDriftTests),
        ["src/Admin.Host/Broker/PlatformQueues.cs"] = typeof(QueueDriftTests),
        ["src/Admin.Host/Config/AdminOptions.cs"] = typeof(ComposeDriftTests),
        ["src/Admin.Host/Config/AdopterManifest.cs"] = typeof(ProcessStateDriftTests),
        ["src/Admin.Web/src/app/features/scenario/scenario-processes.ts"] = typeof(ProcessStateDriftTests),
        ["src/Admin.Host/Api/SampleImage.cs"] = typeof(ObjectStoreDriftTests),
        ["src/Admin.Host/Compose/ComposeModelCheck.cs"] = typeof(ComposeDriftTests),
        ["src/Admin.Host/Fakes/FakeErasures.cs"] = typeof(ErasureHoldersDriftTests),
        ["src/Admin.Host/Fakes/FakeKeycloak.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Fakes/FakeObjectStore.cs"] = typeof(ObjectStoreDriftTests),
        ["src/Admin.Host/Fakes/FakeOrders.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Fakes/FakeRefunds.cs"] = typeof(RefundDriftTests),
        ["src/Admin.Host/Fakes/FixtureRecordings.cs"] = typeof(GameDayDriftTests),
        ["src/Admin.Host/Fakes/RunbookRecordings.cs"] = typeof(GameDayDriftTests),
        ["src/Admin.Host/Identity/IdentityEndpoints.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Identity/RealmUser.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Mail/MailContracts.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Mail/MailSinkClient.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Privacy/ErasureHolders.cs"] = typeof(ErasureHoldersDriftTests),
        ["src/Admin.Host/Scenario/ReviewFlagService.cs"] = typeof(RunLocallyDriftTests),
        ["src/Admin.Host/Stack/LoadRunService.cs"] = typeof(LoadRunDriftTests),
        ["src/Admin.Host/Stack/PlatformProbe.cs"] = typeof(ObjectStoreDriftTests),
        ["src/Admin.Host/Stack/StressRunService.cs"] = typeof(StressRunDriftTests),
        ["src/Admin.Host/Fakes/StressRunRecordings.cs"] = typeof(StressRunDriftTests),
        ["src/Admin.Host/Fakes/FakePlatformScripts.cs"] = typeof(StressRunDriftTests),
        ["src/Admin.Host/Stack/ScenarioControl.cs"] = typeof(ComposeDriftTests),
        ["src/Admin.Host/Stack/WorkstationDoctor.cs"] = typeof(ComposeDriftTests),
        ["src/Admin.Host/Telemetry/GoldenSignals.cs"] = typeof(GoldenSignalsDriftTests),
        ["src/Admin.Host/Telemetry/OutboxSignals.cs"] = typeof(OutboxSignalsDriftTests),
        ["src/Admin.Host/Telemetry/WaitingAlerts.cs"] = typeof(WaitingAlertsDriftTests),
        ["src/Admin.Host/Telemetry/GrafanaContracts.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Trace/EventTraceService.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Host/Trace/SpanRecogniser.cs"] = typeof(LiteralDriftTests),
        ["src/Admin.Web/src/app/features/erasure/erasure-run.ts"] = typeof(LiteralDriftTests),
        ["src/Admin.Web/src/app/features/logs/compose-services.ts"] = typeof(ComposeDriftTests),
        ["src/Admin.Web/src/app/features/runbooks/game-day-lines.ts"] = typeof(GameDayDriftTests),
        ["src/Admin.Web/src/app/features/scenario/scenario-image.ts"] = typeof(ObjectStoreDriftTests),
        ["src/Admin.Web/src/app/features/scenario/scenario-run.ts"] = typeof(LiteralDriftTests),
        ["src/Admin.Web/src/app/features/scenario/scenario-saga.ts"] = typeof(LiteralDriftTests),
        ["src/Admin.Web/src/app/features/scenario/scenario-verdicts.ts"] = typeof(LiteralDriftTests),
    };

    /// <summary>
    /// Files that name the backend and need no drift check of their own, each with why: a recording the fakes replay
    /// is kept current by re-recording it.
    /// </summary>
    private static readonly Dictionary<string, string> CitesWithoutCopying = new(StringComparer.Ordinal)
    {
        ["src/Admin.Host/Admin.Host.csproj"] = "says where the assistant's packages come from; it pins nothing",
        ["src/Admin.Host/appsettings.json"] = "names the sibling clone's default directory, validated at start",
        ["src/Admin.Host/Fakes/fixtures/compose-ps.jsonl"] =
            "a docker compose ps that FixtureRecordings re-records; receipts and exchange rows are by hand till then",
        ["src/Admin.Host/Api/OpenApiReader.cs"] = "names where a document's example comes from, and reads the documents live",
        ["src/Admin.Web/src/app/features/scenario/scenario-waits.ts"] =
            "says a product-specific signal would be a backend change",
        ["src/Admin.Web/src/app/workspace/widgets/note/note-presets.ts"] = "its diagrams label a box with the repository's name; no value is copied from it",
    };

    [Fact]
    public void Every_file_citing_the_backend_has_a_drift_check_or_a_reason_it_needs_none()
    {
        Citing().Where(f => !Checked.ContainsKey(f) && !CitesWithoutCopying.ContainsKey(f)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_listed_file_exists_and_still_cites_the_backend()
    {
        HashSet<string> citing = [.. Citing()];

        Checked.Keys.Concat(CitesWithoutCopying.Keys).Where(f => !citing.Contains(f)).ShouldBeEmpty();
    }

    [Fact]
    public void The_scan_reaches_both_products()
    {
        string[] citing = [.. Citing()];

        citing.ShouldContain(f => f.StartsWith("src/Admin.Host/", StringComparison.Ordinal));
        citing.ShouldContain(f => f.StartsWith("src/Admin.Web/src/", StringComparison.Ordinal));
        citing.ShouldContain(f => f.EndsWith(".csproj", StringComparison.Ordinal));
        citing.ShouldContain(f => f.EndsWith(".jsonl", StringComparison.Ordinal));
    }

    /// <summary>
    /// The host's and the MCP route's C#, project files and JSON fixtures, and the SPA's TypeScript and JSON, specs
    /// excluded: a fixture path in a spec is test data, not a copy. .NET build output is outside every root by
    /// Directory.Build.props; the SPA's build lands in the host's wwwroot, which is skipped.
    /// </summary>
    private static IEnumerable<string> Citing()
    {
        (string Root, string Pattern)[] scanned =
        [
            ("src/Admin.Host", "*.cs"),
            ("src/Admin.Host", "*.csproj"),
            ("src/Admin.Host", "*.json"),
            ("src/Admin.Host", "*.jsonl"),
            ("src/Admin.Mcp", "*.cs"),
            ("src/Admin.Mcp", "*.csproj"),
            ("src/Admin.Mcp", "*.json"),
            ("src/Admin.Web/src", "*.ts"),
            ("src/Admin.Web/src", "*.json"),
            ("src/Admin.Web/public", "*.json"),
        ];
        string wwwroot = Path.Combine(Backend.AdminRoot, "src", "Admin.Host", "wwwroot") + Path.DirectorySeparatorChar;

        foreach ((string root, string pattern) in scanned)
        {
            foreach (string file in Directory.EnumerateFiles(
                Path.Combine(Backend.AdminRoot, root),
                pattern,
                SearchOption.AllDirectories))
            {
                if (Path.GetFullPath(file).StartsWith(wwwroot, StringComparison.Ordinal)
                    || file.EndsWith(".spec.ts", StringComparison.Ordinal)
                    || !File.ReadAllText(file).Contains(Citation, StringComparison.Ordinal))
                {
                    continue;
                }

                yield return Path.GetRelativePath(Backend.AdminRoot, file).Replace('\\', '/');
            }
        }
    }
}
