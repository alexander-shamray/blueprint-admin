using System.Text.RegularExpressions;
using Admin.Host.Tests.Drift;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The merged tables' readers, not what they found (adopter manifest design §11): no code outside the merge names the
/// compiled-in service, queue, route or span table, so none skips a manifest silently; the platform's rows alone are
/// <c>StackServices.Platform</c>.
/// </summary>
public sealed partial class StackServicesReadersTests
{
    /// <summary>The merge, and the load checks comparing a manifest with the platform.</summary>
    private static readonly string[] Merge =
    [
        "src/Admin.Host/Config/StackServices.cs",
        "src/Admin.Host/Config/AdopterManifest.cs",
    ];

    /// <summary>Each table's pattern, and its owner, the one file beyond the merge that may name it.</summary>
    private static readonly (string Table, Regex Pattern, string Owner)[] Tables =
    [
        ("services", ServicesTable(), "src/Admin.Host/Config/PlatformServices.cs"),
        ("queues", QueuesTable(), "src/Admin.Host/Broker/PlatformQueues.cs"),
        ("routes", RoutesTable(), "src/Admin.Host/Api/GatewayRoutes.cs"),
        ("spans", SpansTable(), "src/Admin.Host/Trace/SpanRecogniser.cs"),
    ];

    [GeneratedRegex(@"\bPlatformServices\.(All|WithUrl|WithOpenApi)\b")]
    private static partial Regex ServicesTable();

    [GeneratedRegex(@"\bPlatformQueues\.(Table|ConsumerOf)\b")]
    private static partial Regex QueuesTable();

    [GeneratedRegex(@"\bGatewayRoutes\.(Routes|PolicyFor)\b")]
    private static partial Regex RoutesTable();

    [GeneratedRegex(@"\bSpanRecogniser\.Table\b")]
    private static partial Regex SpansTable();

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
               where !Merge.Contains(f) && t.Owner != f
               where t.Pattern.IsMatch(CSharpCode.Of(File.ReadAllText(Path.Combine(Backend.AdminRoot, f))))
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
        Merge.Concat(Tables.Select(t => t.Owner)).ShouldAllBe(f => sources.Contains(f));

        // The merge reads all four tables in code, so a lexer that blanked a whole file would fail here.
        string merge = CSharpCode.Of(File.ReadAllText(Path.Combine(Backend.AdminRoot, Merge[0])));
        Tables.ShouldAllBe(t => t.Pattern.IsMatch(merge));

        ServicesTable().IsMatch("PlatformServices.All.Select(s => s.Name)").ShouldBeTrue();
        ServicesTable().IsMatch("PlatformServices.WithUrl.Any()").ShouldBeTrue();
        ServicesTable().IsMatch("PlatformServices.Shipping.SpanService").ShouldBeFalse();
        ServicesTable().IsMatch("StackServices.Platform.WithUrl").ShouldBeFalse();
        QueuesTable().IsMatch("PlatformQueues.Table.Select(q => q.Name)").ShouldBeTrue();
        QueuesTable().IsMatch("PlatformQueues.ConsumerOf(name)").ShouldBeTrue();
        QueuesTable().IsMatch("PlatformQueues.Projection").ShouldBeFalse();
        RoutesTable().IsMatch("foreach (var r in GatewayRoutes.Routes)").ShouldBeTrue();
        RoutesTable().IsMatch("GatewayRoutes.PolicyFor(method, path, routes)").ShouldBeTrue();
        RoutesTable().IsMatch("GatewayRoutes.Direct").ShouldBeFalse();
        RoutesTable().IsMatch("StackServices.Platform.PolicyFor(method, path)").ShouldBeFalse();
        SpansTable().IsMatch("SpanRecogniser.Kind(span, SpanRecogniser.Table)").ShouldBeTrue();
        SpansTable().IsMatch("SpanRecogniser.Kind(span, stack.Spans)").ShouldBeFalse();
        SpansTable().IsMatch("SpanRecogniser.OutboxTable").ShouldBeFalse();
    }

    [Fact]
    public void Only_code_is_judged_and_a_read_in_an_interpolation_hole_is_code()
    {
        string[] mentions =
        [
            "/// <see cref=\"PlatformQueues.Table\"/>",
            "// GatewayRoutes.Routes",
            "/* PlatformServices.All */",
            "string s = \"PlatformQueues.Table gained since\";",
            "string s = @\"GatewayRoutes.Routes \"\"quoted\"\"\";",
            "string s = \"\"\"PlatformServices.All\"\"\";",
            "string s = $\"PlatformQueues.Table {n} http://x\";",
            "char c = '\"'; // PlatformQueues.Table",
            "string s = $\"{{PlatformQueues.Table}}\";",
        ];
        string[] reads =
        [
            "int n = PlatformQueues.Table.Length; // a count",
            "string s = $\"{PlatformQueues.Table.Length} queues\";",
            "string s = $\"http://x/{PlatformQueues.Table[0].Name}\";",
            "string s = $\"{a}\" + PlatformQueues.Table[0].Name + \"y\";",
            "string s = $@\"{a}\" + GatewayRoutes.Routes[0].Prefix + @\"y\";",
            "string s = $\"\"\"{GatewayRoutes.Routes.Count}\"\"\";",
            "string s = $\"queues {string.Join(\", \", PlatformQueues.Table.Select(q => q.Name))}.\";",
            "string s = $\"{d[\"k\"]} {GatewayRoutes.Routes.Count}\";",
            "string s = $@\"a\\\" + GatewayRoutes.Routes[0].Prefix;",
            "string s = $@\"line\nnext {GatewayRoutes.Routes.Count}\";",
            "string s = $$\"\"\"{{{PlatformQueues.Table.Length}}}\"\"\";",
            "string s = $\"{{{PlatformQueues.Table.Length}}}\";",
            "string s = \"a\" + GatewayRoutes.Routes[0].Prefix;",
        ];

        mentions.ShouldAllBe(m => !Tables.Any(t => t.Pattern.IsMatch(CSharpCode.Of(m))));
        reads.ShouldAllBe(r => Tables.Any(t => t.Pattern.IsMatch(CSharpCode.Of(r))), "each read");
    }
}
