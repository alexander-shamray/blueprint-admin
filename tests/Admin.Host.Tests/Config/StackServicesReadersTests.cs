using System.Text.RegularExpressions;
using Admin.Host.Tests.Drift;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The readers of the service table, not what they found (adopter manifest design §11): outside the merge and the
/// drift tests, no code names <c>PlatformServices.All</c> or the two views over it, so a new reader takes
/// <c>StackServices</c> and cannot skip a loaded manifest silently. A reader that wants the platform's rows alone, as
/// the fakes' recordings do, says so by naming <c>StackServices.Platform</c>. The queue, route and span tables join
/// this test when their merge is built; until then a manifest holding their rows is refused.
/// </summary>
public sealed partial class StackServicesReadersTests
{
    /// <summary>The array's owner, the merge, and the load checks comparing a manifest with the platform.</summary>
    private static readonly string[] Allowed =
    [
        "src/Admin.Host/Config/PlatformServices.cs",
        "src/Admin.Host/Config/StackServices.cs",
        "src/Admin.Host/Config/AdopterManifest.cs",
    ];

    [GeneratedRegex(@"\bPlatformServices\.(All|WithUrl|WithOpenApi)\b")]
    private static partial Regex CompiledIn();

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(Path.Combine(Backend.AdminRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Backend.AdminRoot, f).Replace('\\', '/'));

    [Fact]
    public void No_code_outside_the_merge_names_the_compiled_in_service_table()
    {
        string[] readers =
        [
            .. Sources()
                .Where(f => !Allowed.Contains(f))
                .Where(f => CompiledIn().IsMatch(File.ReadAllText(Path.Combine(Backend.AdminRoot, f)))),
        ];

        readers.ShouldBeEmpty("Read StackServices, or StackServices.Platform for the platform's rows alone.");
    }

    [Fact]
    public void The_scan_reaches_every_reader_the_merge_replaced_and_its_pattern_finds_each_name()
    {
        string[] sources = [.. Sources()];

        sources.ShouldContain("src/Admin.Host/Platform/PlatformMap.cs");
        sources.ShouldContain("src/Admin.Host/Stack/StressRunService.cs");
        sources.ShouldContain("src/Admin.Host/Fakes/FakePlatformHandler.cs");
        sources.ShouldContain("src/Admin.Host/Fakes/FixtureRecordings.cs");
        sources.ShouldContain("src/Admin.Mcp/McpServer.cs");
        Allowed.ShouldAllBe(f => sources.Contains(f));

        CompiledIn().IsMatch("PlatformServices.All.Select(s => s.Name)").ShouldBeTrue();
        CompiledIn().IsMatch("PlatformServices.WithUrl.Any()").ShouldBeTrue();
        CompiledIn().IsMatch("<see cref=\"PlatformServices.WithOpenApi\"/>").ShouldBeTrue();
        CompiledIn().IsMatch("PlatformServices.Shipping.SpanService").ShouldBeFalse();
        CompiledIn().IsMatch("StackServices.Platform.WithUrl").ShouldBeFalse();
    }
}
