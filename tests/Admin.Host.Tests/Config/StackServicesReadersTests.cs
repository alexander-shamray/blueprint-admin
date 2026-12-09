using System.Text.RegularExpressions;
using Admin.Host.Tests.Drift;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The merged tables' readers, not what they found (adopter manifest design §11): no code outside the merge names
/// <c>PlatformServices.All</c>, <c>PlatformQueues.Table</c> or <c>GatewayRoutes.Routes</c>, or a read of one, so none
/// skips a manifest silently; the platform's rows alone are <c>StackServices.Platform</c>. The span table joins when
/// its merge is built.
/// </summary>
public sealed partial class StackServicesReadersTests
{
    /// <summary>The merge, and the load checks comparing a manifest with the platform.</summary>
    private static readonly string[] Merge =
    [
        "src/Admin.Host/Config/StackServices.cs",
        "src/Admin.Host/Config/AdopterManifest.cs",
    ];

    /// <summary>
    /// Each table's pattern, and the files that may name it beyond the merge: its owner, and a comment naming the
    /// platform's rows where only they are meant, as the erasure holders' privacy queues and a recording's are.
    /// </summary>
    private static readonly (string Table, Regex Pattern, string[] Allowed)[] Tables =
    [
        ("services", ServicesTable(), ["src/Admin.Host/Config/PlatformServices.cs"]),
        (
            "queues",
            QueuesTable(),
            [
                "src/Admin.Host/Broker/PlatformQueues.cs",
                "src/Admin.Host/Config/PlatformServices.cs",
                "src/Admin.Host/Privacy/ErasureHolders.cs",
                "src/Admin.Host/Fakes/FixtureRecordings.cs",
            ]),
        ("routes", RoutesTable(), ["src/Admin.Host/Api/GatewayRoutes.cs", "src/Admin.Host/Config/PlatformServices.cs"]),
    ];

    [GeneratedRegex(@"\bPlatformServices\.(All|WithUrl|WithOpenApi)\b")]
    private static partial Regex ServicesTable();

    [GeneratedRegex(@"\bPlatformQueues\.(Table|ConsumerOf)\b")]
    private static partial Regex QueuesTable();

    [GeneratedRegex(@"\bGatewayRoutes\.(Routes|PolicyFor)\b")]
    private static partial Regex RoutesTable();

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(Path.Combine(Backend.AdminRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Backend.AdminRoot, f).Replace('\\', '/'));

    [Fact]
    public void No_code_outside_the_merge_names_a_compiled_in_table()
    {
        string[] readers =
        [
            .. from f in Sources()
               from t in Tables
               where !Merge.Contains(f) && !t.Allowed.Contains(f)
               where t.Pattern.IsMatch(File.ReadAllText(Path.Combine(Backend.AdminRoot, f)))
               select $"{f} names the compiled-in {t.Table}",
        ];

        readers.ShouldBeEmpty("Read StackServices, or StackServices.Platform for the platform's rows alone.");
    }

    [Fact]
    public void The_scan_reaches_every_reader_the_merge_replaced_and_its_patterns_find_each_name()
    {
        string[] sources = [.. Sources()];

        sources.ShouldContain("src/Admin.Host/Platform/PlatformMap.cs");
        sources.ShouldContain("src/Admin.Host/Stack/StressRunService.cs");
        sources.ShouldContain("src/Admin.Host/Fakes/FakePlatformHandler.cs");
        sources.ShouldContain("src/Admin.Mcp/McpServer.cs");
        sources.ShouldContain("src/Admin.Host/Broker/BrokerService.cs");
        sources.ShouldContain("src/Admin.Host/Trace/EventTraceService.cs");
        sources.ShouldContain("src/Admin.Host/Api/OpenApiReader.cs");
        sources.ShouldContain("src/Admin.Host/Api/CuratedOperations.cs");
        sources.ShouldContain("src/Admin.Host/Fakes/FakeGateway.cs");
        Merge.Concat(Tables.SelectMany(t => t.Allowed)).ShouldAllBe(f => sources.Contains(f));

        ServicesTable().IsMatch("PlatformServices.All.Select(s => s.Name)").ShouldBeTrue();
        ServicesTable().IsMatch("PlatformServices.WithUrl.Any()").ShouldBeTrue();
        ServicesTable().IsMatch("<see cref=\"PlatformServices.WithOpenApi\"/>").ShouldBeTrue();
        ServicesTable().IsMatch("PlatformServices.Shipping.SpanService").ShouldBeFalse();
        ServicesTable().IsMatch("StackServices.Platform.WithUrl").ShouldBeFalse();
        QueuesTable().IsMatch("PlatformQueues.Table.Select(q => q.Name)").ShouldBeTrue();
        QueuesTable().IsMatch("PlatformQueues.ConsumerOf(name)").ShouldBeTrue();
        QueuesTable().IsMatch("PlatformQueues.Projection").ShouldBeFalse();
        RoutesTable().IsMatch("foreach (var r in GatewayRoutes.Routes)").ShouldBeTrue();
        RoutesTable().IsMatch("GatewayRoutes.PolicyFor(method, path, routes)").ShouldBeTrue();
        RoutesTable().IsMatch("GatewayRoutes.Direct").ShouldBeFalse();
        RoutesTable().IsMatch("StackServices.Platform.PolicyFor(method, path)").ShouldBeFalse();
    }
}
