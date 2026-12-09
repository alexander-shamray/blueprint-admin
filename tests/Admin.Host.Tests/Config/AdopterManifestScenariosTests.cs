using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A manifest's scenarios (adopter manifest design §4.7): the checks of §5.8, each of which refuses its scenario and
/// leaves the manifest loaded and its other scenarios listed; the version that may hold them (§4); and their part of
/// the read (§7).
/// </summary>
public sealed class AdopterManifestScenariosTests
{
    private const string Path = "C:/adopter/console-manifest.json";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The design's example scenario, on the loyalty fixture, beside a second scenario that stays good.
    /// </summary>
    internal static JsonObject Loyalty()
    {
        JsonObject manifest = AdopterManifestProcessesTests.Loyalty();
        manifest["schemaVersion"] = 2;
        manifest["name"] = "acme-shop";
        manifest["scenarios"] = new JsonArray(Example(), Quiet());

        return manifest;
    }

    private static JsonObject Example() => JsonNode.Parse("""
        {
          "name": "points-under-lag",
          "title": "Points awarded while the outbox lags",
          "intro": "Cause outbox growth, publish a product, order two of it, wait for the award, then restore.",
          "owner": "acme/shop-stack docs/flows/points-award.md",
          "steps": [
            { "id": "lag", "kind": "cause", "runbook": "outbox-growth", "within": 300 },
            {
              "id": "publish", "kind": "call", "operation": "catalog:PublishProduct", "as": "demo",
              "save": { "product": "" }
            },
            {
              "id": "place",
              "kind": "call",
              "operation": "ordering:PlaceOrder",
              "as": "demo",
              "set": [
                { "field": "items.0.productId", "from": "product" },
                { "field": "items.0.quantity", "value": 2 }
              ],
              "save": { "order": "" }
            },
            { "id": "awarded", "kind": "wait", "process": "points-award", "state": "Awarded", "within": 120 },
            {
              "id": "points",
              "kind": "wait",
              "operation": "loyalty:GetAward",
              "as": "demo",
              "path": { "id": { "from": "order" } },
              "expect": 200,
              "field": "points",
              "equals": 20,
              "within": 60
            },
            { "id": "unlag", "kind": "restore", "runbook": "outbox-growth", "within": 300 }
          ]
        }
        """)!.AsObject();

    private static JsonObject Quiet() => JsonNode.Parse("""
        {
          "name": "publish-only",
          "title": "Publish a product",
          "intro": "Publish one product.",
          "owner": "acme/shop-stack docs/flows/publish.md",
          "steps": [{ "id": "publish", "kind": "call", "operation": "catalog:PublishProduct" }]
        }
        """)!.AsObject();

    private static ManifestLoad Read(JsonObject manifest) =>
        AdopterManifest.Read(Path, manifest.ToJsonString(), new AdminOptions());

    private static JsonObject Step(JsonObject manifest, int index) =>
        manifest["scenarios"]![0]!["steps"]![index]!.AsObject();

    private static JsonArray Steps(JsonObject manifest) => manifest["scenarios"]![0]!["steps"]!.AsArray();

    /// <summary>
    /// The manifest loads, the first scenario is refused naming <paramref name="reason"/>, and the second runs.
    /// </summary>
    private static void ShouldRefuseScenario(JsonObject manifest, string reason)
    {
        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        load.Services.ShouldNotBeEmpty();
        load.Processes.ShouldNotBeEmpty();
        load.Scenarios.Count.ShouldBe(2);
        load.Scenarios[0].Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Scenarios[0].Errors));
        load.Scenarios[1].Errors.ShouldBeEmpty();
    }

    [Fact]
    public void The_example_loads_with_its_scenarios_in_order_and_none_refused()
    {
        ManifestLoad load = Read(Loyalty());

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        load.Name.ShouldBe("acme-shop");
        load.Scenarios.Select(s => s.Name).ShouldBe(["points-under-lag", "publish-only"]);
        load.Scenarios.ShouldAllBe(s => s.Errors.Count == 0);
        load.Scenarios[0].Steps!.Value.GetArrayLength().ShouldBe(6);
    }

    [Fact]
    public void The_read_carries_the_name_and_each_scenario_as_written_with_its_failures()
    {
        JsonObject manifest = Loyalty();
        Step(manifest, 0)["within"] = 0;
        StackServices stack = new(Read(manifest));

        ManifestView view = ManifestView.Of(stack, new AdminOptions());

        view.Name.ShouldBe("acme-shop");
        view.Counts.Scenarios.ShouldBe(2);
        view.Scenarios[0].Errors.ShouldNotBeEmpty();
        view.Scenarios[1].Errors.ShouldBeEmpty();
        JsonElement json = JsonSerializer.SerializeToElement(view, Web);
        JsonElement first = json.GetProperty("scenarios")[0];
        first.GetProperty("title").GetString().ShouldBe("Points awarded while the outbox lags");
        first.GetProperty("steps")[1].GetProperty("save").GetProperty("product").GetString().ShouldBe(string.Empty);
    }

    [Fact]
    public void A_version_1_manifest_holding_scenarios_or_a_name_is_refused_whole()
    {
        JsonObject scenarios = Loyalty();
        scenarios["schemaVersion"] = 1;
        scenarios.Remove("name");

        ManifestLoad load = Read(scenarios);

        load.State.ShouldBe(ManifestState.Refused);
        load.Scenarios.ShouldBeEmpty();
        load.Errors.ShouldContain(e => e.Contains("holds scenarios", StringComparison.Ordinal));

        JsonObject named = AdopterManifestProcessesTests.Loyalty();
        named["name"] = "acme-shop";
        Read(named).Errors.ShouldContain(e => e.Contains("holds name", StringComparison.Ordinal));
    }

    [Fact]
    public void A_version_2_manifest_needs_a_name_that_is_an_identifier()
    {
        JsonObject missing = Loyalty();
        missing.Remove("name");
        Read(missing).Errors.ShouldContain(e => e.Contains("has no name", StringComparison.Ordinal));

        JsonObject wrong = Loyalty();
        wrong["name"] = "Acme Shop";
        Read(wrong).Errors.ShouldContain(e => e.Contains("name 'Acme Shop'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_scenarios_array_and_its_bound_are_the_whole_manifests_check()
    {
        JsonObject notArray = Loyalty();
        notArray["scenarios"] = new JsonObject();
        Read(notArray).State.ShouldBe(ManifestState.Refused);

        JsonObject tooMany = Loyalty();
        JsonArray array = tooMany["scenarios"]!.AsArray();

        for (int i = array.Count; i <= AdopterManifest.MaxScenarios; i++)
        {
            JsonObject extra = Quiet();
            extra["name"] = $"extra-{i}";
            array.Add(extra);
        }

        ManifestLoad load = Read(tooMany);
        load.State.ShouldBe(ManifestState.Refused);
        load.Errors.ShouldContain(e => e.Contains($"at most {AdopterManifest.MaxScenarios}", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_manifest_has_no_scenarios()
    {
        JsonObject manifest = Loyalty();
        manifest["services"]![0]!["colour"] = "blue";

        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Scenarios.ShouldBeEmpty();
    }

    [Fact]
    public void A_scenario_named_as_an_earlier_one_is_a_clash_and_the_earlier_runs()
    {
        JsonObject manifest = Loyalty();
        manifest["scenarios"]![1]!["name"] = "points-under-lag";

        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Loaded);
        load.Scenarios[0].Errors.ShouldBeEmpty();
        load.Scenarios[1].Errors.ShouldContain(e => e.Contains("as an earlier scenario", StringComparison.Ordinal));
    }

    [Fact]
    public void A_scenario_that_is_not_an_object_is_refused_alone() =>
        ShouldRefuseScenarioAt0(new JsonArray(JsonValue.Create("points"), Quiet()), "is not an object");

    private static void ShouldRefuseScenarioAt0(JsonArray scenarios, string reason)
    {
        JsonObject manifest = Loyalty();
        manifest["scenarios"] = scenarios;
        ShouldRefuseScenario(manifest, reason);
    }

    public static TheoryData<string, string> Shapes => new()
    {
        { "unknown-scenario-key", "unknown key 'colour'" },
        { "unknown-step-key", "unknown key 'colour'" },
        { "no-title", "has no title" },
        { "long-intro", $"1 to {AdopterManifest.MaxIntro}" },
        { "name", "name 'Points'" },
        { "no-steps", "1 to 32 steps" },
        { "too-many-steps", "1 to 32 steps" },
        { "kind", "not call, wait, cause or restore" },
        { "id", "id 'Lag'" },
        { "long-id", $"1 to {AdopterManifest.MaxStepId}" },
        { "mixed-wait", "unknown key 'operation'" },
        { "operation", "not a catalogue id" },
        { "as", "as 'demo user'" },
        { "runbook", "not a runbook's name" },
        { "phase", "phase 'Outbox Growth'" },
        { "within-0", "from 1 to 600" },
        { "within-601", "from 1 to 600" },
        { "within-fraction", "from 1 to 600" },
        { "expect", "from 100 to 599" },
        { "deep-path", "not a path" },
        { "empty-set-field", "never the whole body" },
        { "saved-name", "save names '1product'" },
        { "object-value", "not a string, number, boolean or null" },
        { "both", "both a value and a from" },
        { "neither", "neither a value nor a from" },
        { "equals-array", "equals is not a string" },
        { "no-field", "has no field" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Each_shape_check_refuses_its_scenario_alone(string fault, string reason)
    {
        JsonObject manifest = Loyalty();
        JsonObject scenario = manifest["scenarios"]![0]!.AsObject();

        switch (fault)
        {
            case "unknown-scenario-key":
                scenario["colour"] = "blue";
                break;
            case "unknown-step-key":
                Step(manifest, 1)["colour"] = "blue";
                break;
            case "no-title":
                scenario.Remove("title");
                break;
            case "long-intro":
                scenario["intro"] = new string('a', AdopterManifest.MaxIntro + 1);
                break;
            case "name":
                scenario["name"] = "Points";
                break;
            case "no-steps":
                scenario["steps"] = new JsonArray();
                break;
            case "too-many-steps":
                for (int i = 0; i < AdopterManifest.MaxSteps; i++)
                {
                    Steps(manifest).Add(
                        new JsonObject { ["id"] = $"more-{i}", ["kind"] = "call", ["operation"] = "a:b" });
                }

                break;
            case "kind":
                Step(manifest, 1)["kind"] = "drain";
                break;
            case "id":
                Step(manifest, 0)["id"] = "Lag";
                break;
            case "long-id":
                Step(manifest, 1)["id"] = "p" + new string('a', AdopterManifest.MaxStepId);
                break;
            case "mixed-wait":
                Step(manifest, 3)["operation"] = "loyalty:GetAward";
                break;
            case "operation":
                Step(manifest, 1)["operation"] = "PublishProduct";
                break;
            case "as":
                Step(manifest, 1)["as"] = "demo user";
                break;
            case "runbook":
                Step(manifest, 0)["runbook"] = "../outbox";
                break;
            case "phase":
                Step(manifest, 0)["phase"] = "Outbox Growth";
                break;
            case "within-0":
                Step(manifest, 0)["within"] = 0;
                break;
            case "within-601":
                Step(manifest, 3)["within"] = 601;
                break;
            case "within-fraction":
                Step(manifest, 4)["within"] = 1.5;
                break;
            case "expect":
                Step(manifest, 4)["expect"] = 99;
                break;
            case "deep-path":
                Step(manifest, 4)["field"] = "a.b.c.d.e.f.g.h.i";
                break;
            case "empty-set-field":
                Step(manifest, 2)["set"]![1]!["field"] = string.Empty;
                break;
            case "saved-name":
                Step(manifest, 1)["save"] = new JsonObject { ["1product"] = string.Empty };
                break;
            case "object-value":
                Step(manifest, 2)["set"]![1]!["value"] = new JsonObject();
                break;
            case "both":
                Step(manifest, 2)["set"]![0]!["value"] = 1;
                break;
            case "neither":
                Step(manifest, 4)["path"]!["id"] = new JsonObject();
                break;
            case "equals-array":
                Step(manifest, 4)["equals"] = new JsonArray();
                break;
            case "no-field":
                Step(manifest, 4).Remove("field");
                break;
        }

        ShouldRefuseScenario(manifest, reason);
    }

    public static TheoryData<string, string> Agreements => new()
    {
        { "duplicate-id", "named as an earlier step" },
        { "from-unsaved", "takes 'product', which no step before it saves" },
        { "from-later", "takes 'order', which no step before it saves" },
        { "unknown-process", "no process of this manifest" },
        { "process-before-order", "whose id is 'order', which no step before it saves" },
        { "cause-unrestored", "has no restore of it after the cause" },
        { "restore-uncaused", "which no step before it causes" },
        { "caused-twice", "which an earlier step causes already" },
    };

    [Theory]
    [MemberData(nameof(Agreements))]
    public void Each_consistency_check_refuses_its_scenario_alone(string fault, string reason)
    {
        JsonObject manifest = Loyalty();
        JsonArray steps = Steps(manifest);

        switch (fault)
        {
            case "duplicate-id":
                Step(manifest, 2)["id"] = "publish";
                break;
            case "from-unsaved":
                Step(manifest, 1).Remove("save");
                break;
            case "from-later":
                JsonNode points = steps[4]!;
                steps.RemoveAt(4);
                steps.Insert(2, points);
                break;
            case "unknown-process":
                Step(manifest, 3)["process"] = "points-expiry";
                break;
            case "process-before-order":
                Step(manifest, 2)["save"] = new JsonObject { ["placed"] = string.Empty };
                break;
            case "cause-unrestored":
                steps.RemoveAt(5);
                break;
            case "restore-uncaused":
                steps.RemoveAt(0);
                break;
            case "caused-twice":
                steps.Insert(
                    1,
                    new JsonObject
                    {
                        ["id"] = "again",
                        ["kind"] = "cause",
                        ["runbook"] = "outbox-growth",
                        ["within"] = 60,
                    });
                break;
        }

        ShouldRefuseScenario(manifest, reason);
    }
}
