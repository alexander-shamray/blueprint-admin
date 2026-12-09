using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Drift;

/// <summary>
/// What the console copies from blueprint-backend's ADR-277 read (adopter manifest design §4.6): the
/// <c>{id:guid}</c> pattern and the 404 for no instance that <c>MapProcessState</c> gives every service's read.
/// </summary>
public sealed class ProcessStateDriftTests
{
    [Fact]
    public void The_read_takes_an_id_guid_and_answers_404_where_no_instance_is_kept()
    {
        string mapping = Backend.Read("src", "BuildingBlocks", "Common.Web", "ProcessStateExtensions.cs");

        mapping.ShouldContain("<c>{id:guid}</c>");
        mapping.ShouldContain("state is null ? Results.NotFound() : Results.Ok(state)");
        ManifestProcess.IdSegment.ShouldBe("{id}");
    }
}
