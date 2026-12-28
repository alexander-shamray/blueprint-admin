using System.Text.RegularExpressions;
using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Drift;

/// <summary>
/// What the console copies from blueprint-backend's ADR-277 read (adopter manifest design §4.6, §6.1): the members of
/// <c>ProcessState</c> that <c>scenario-processes.ts</c> reads, and the <c>{id:guid}</c> pattern and the 404 for no
/// instance that <c>MapProcessState</c> gives every service's read.
/// </summary>
public sealed partial class ProcessStateDriftTests
{
    [Fact]
    public void The_strip_reads_the_members_of_the_backends_process_state_by_their_json_names()
    {
        string record = Backend.Read("src", "BuildingBlocks", "Common.Application", "ProcessState.cs");
        Match declared = PositionalRecord().Match(record);
        declared.Success.ShouldBeTrue("ProcessState is no longer a positional record this test can read");

        string[] members =
        [
            .. declared.Groups["members"].Value.Split(',')
                .Select(m => m.Trim().Split(' ')[^1])
                .Select(name => char.ToLowerInvariant(name[0]) + name[1..]),
        ];

        members.ShouldBe(["process", "id", "state", "since", "waitsFor"]);
        StripSource().ShouldContain($"const {{ {string.Join(", ", members)} }} = o;");
    }

    [Fact]
    public void The_read_takes_an_id_guid_and_answers_404_where_no_instance_is_kept()
    {
        string mapping = Backend.Read("src", "BuildingBlocks", "Common.Web", "ProcessStateExtensions.cs");

        mapping.ShouldContain("<c>{id:guid}</c>");
        mapping.ShouldContain("state is null ? Results.NotFound() : Results.Ok(state)");
        ManifestProcess.IdSegment.ShouldBe("{id}");
    }

    private static string StripSource() => File.ReadAllText(Path.Combine(
        Backend.AdminRoot,
        "src",
        "Admin.Web",
        "src",
        "app",
        "features",
        "scenario",
        "scenario-processes.ts"));

    [GeneratedRegex(@"public record ProcessState\((?<members>[^)]*)\)")]
    private static partial Regex PositionalRecord();
}
