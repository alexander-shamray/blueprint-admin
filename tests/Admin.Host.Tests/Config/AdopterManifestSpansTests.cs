using System.Text.Json.Nodes;
using Admin.Host.Config;
using Admin.Host.Telemetry;
using Admin.Host.Trace;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A manifest's span labels (adopter manifest design §4.4): their load checks, and the span table that takes them
/// between the platform's labelled rows and its generic ones (§6).
/// </summary>
public sealed class AdopterManifestSpansTests
{
    private const string Path = "C:/adopter/console-manifest.json";

    private const string AwardPoints = "urn:message:Loyalty.Contracts:AwardPoints";

    /// <summary>The loyalty API, and the label its consumer of AwardPoints takes on the timeline.</summary>
    internal static JsonObject Loyalty()
    {
        JsonObject manifest = AdopterManifestTests.Loyalty();
        manifest["spans"] = new JsonArray(new JsonObject
        {
            ["messageUrn"] = AwardPoints,
            ["service"] = "loyalty",
            ["label"] = "Loyalty awards the points",
            ["why"] = "The process span of the consumer of AwardPoints.",
        });

        return manifest;
    }

    private static ManifestLoad Read(JsonObject manifest) =>
        AdopterManifest.Read(Path, manifest.ToJsonString(), new AdminOptions());

    private static JsonObject Row(JsonObject manifest, int index = 0) => manifest["spans"]![index]!.AsObject();

    private static void ShouldRefuse(JsonObject manifest, string reason)
    {
        ManifestLoad load = Read(manifest);

        load.State.ShouldBe(ManifestState.Refused);
        load.Spans.ShouldBeEmpty();
        load.Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Errors));
        new StackServices(load).Spans.ShouldBe(SpanRecogniser.Table);
    }

    private static TempoSpan Process(string service, string urn) => new(
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1",
        "00f067aa0ba902b7",
        null,
        service,
        "AwardPoints process",
        "SPAN_KIND_CONSUMER",
        DateTimeOffset.UnixEpoch,
        TimeSpan.FromMilliseconds(5),
        new Dictionary<string, string>
        {
            ["messaging.operation"] = "process",
            ["messaging.masstransit.message_types"] = urn,
        },
        Failed: false);

    [Fact]
    public void A_loaded_manifests_labels_sit_after_the_platforms_labelled_rows_and_before_its_generic_ones()
    {
        ManifestLoad load = Read(Loyalty());
        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        SpanRule row = load.Spans.ShouldHaveSingleItem();

        StackServices stack = new(load);
        int generic = Array.FindLastIndex(SpanRecogniser.Table, r => r.Label is not null) + 1;

        stack.Spans.Count.ShouldBe(SpanRecogniser.Table.Length + 1);
        stack.Spans.Take(generic).ShouldBe(SpanRecogniser.Table.Take(generic));
        stack.Spans[generic].ShouldBe(row);
        stack.Spans.Skip(generic + 1).ShouldBe(SpanRecogniser.Table.Skip(generic));
        stack.Spans[generic + 1].Label.ShouldBeNull("the first generic row follows the manifest's");
    }

    [Fact]
    public void An_absent_manifest_leaves_the_span_table_equal_to_its_compiled_in_array() =>
        StackServices.Platform.Spans.ShouldBe(SpanRecogniser.Table);

    [Fact]
    public void The_timeline_names_the_adopters_consume_and_every_platform_span_as_it_did()
    {
        StackServices stack = new(Read(Loyalty()));

        SpanRecogniser.Describe(Process("Loyalty.Api", AwardPoints), stack.Spans)
            .ShouldBe("Loyalty awards the points: AwardPoints process (5 ms)");
        SpanRecogniser.Describe(Process("Points.Worker", AwardPoints), stack.Spans)
            .ShouldBe("AwardPoints process (5 ms)", "the row names the loyalty service's spans alone");
        SpanRecogniser.Kind(Process("Points.Worker", AwardPoints), stack.Spans).ShouldBe(TraceEventKind.Consume);

        foreach (TempoSpan span in new[]
        {
            Process("Inventory.Api", SpanRecogniser.ReserveStockUrn),
            Process(SpanRecogniser.ShippingService, SpanRecogniser.OrderPackedUrn),
            Process("Loyalty.Api", SpanRecogniser.OrderPackedUrn),
        })
        {
            SpanRecogniser.Describe(span, stack.Spans).ShouldBe(SpanRecogniser.Describe(span, SpanRecogniser.Table));
        }
    }

    [Fact]
    public void A_row_with_no_service_labels_the_contract_from_any_service()
    {
        JsonObject manifest = Loyalty();
        Row(manifest).Remove("service");
        StackServices stack = new(Read(manifest));

        SpanRecogniser.Describe(Process("Points.Worker", AwardPoints), stack.Spans)
            .ShouldBe("Loyalty awards the points: AwardPoints process (5 ms)");
    }

    [Fact]
    public void Span_shape_is_checked()
    {
        JsonObject noLabel = Loyalty();
        Row(noLabel).Remove("label");
        ShouldRefuse(noLabel, "spans[0] has no label");

        JsonObject noWhy = Loyalty();
        Row(noWhy).Remove("why");
        ShouldRefuse(noWhy, "spans[0] has no why");

        JsonObject notUrn = Loyalty();
        Row(notUrn)["messageUrn"] = "Loyalty.Contracts:AwardPoints";
        ShouldRefuse(notUrn, "does not start with 'urn:'");

        JsonObject unknown = Loyalty();
        Row(unknown)["kind"] = "Consume";
        ShouldRefuse(unknown, "spans[0] has the unknown key 'kind'");

        JsonObject many = Loyalty();
        JsonArray rows = [];
        for (int i = 0; i <= AdopterManifest.MaxSpans; i++)
        {
            rows.Add(new JsonObject { ["messageUrn"] = $"urn:message:Loyalty:M{i}", ["label"] = "l", ["why"] = "w" });
        }

        many["spans"] = rows;
        ShouldRefuse(many, "at most");
    }

    [Theory]
    [InlineData(SpanRecogniser.ReserveStockUrn)]
    [InlineData(SpanRecogniser.AuthorisePaymentUrn)]
    [InlineData(SpanRecogniser.OrderPackedUrn)]
    public void A_contract_a_labelled_platform_row_takes_is_a_clash(string urn)
    {
        JsonObject manifest = Loyalty();
        Row(manifest)["messageUrn"] = urn;

        ShouldRefuse(manifest, $"Span '{urn}' is already the host's");
    }

    [Fact]
    public void A_contract_another_row_has_is_a_clash()
    {
        JsonObject manifest = Loyalty();
        ((JsonArray)manifest["spans"]!).Add(Row(manifest).DeepClone());

        ShouldRefuse(manifest, $"Span '{AwardPoints}' is labelled twice");
    }

    [Fact]
    public void Two_services_that_consume_one_contract_each_take_their_own_label()
    {
        JsonObject manifest = Loyalty();
        manifest["services"]![1]!["spanService"] = "Points.Worker";
        JsonObject second = Row(manifest).DeepClone().AsObject();
        second["service"] = "points";
        second["label"] = "Points counts the award";
        ((JsonArray)manifest["spans"]!).Add(second);

        ManifestLoad load = Read(manifest);
        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        StackServices stack = new(load);

        SpanRecogniser.Describe(Process("Loyalty.Api", AwardPoints), stack.Spans)
            .ShouldBe("Loyalty awards the points: AwardPoints process (5 ms)");
        SpanRecogniser.Describe(Process("Points.Worker", AwardPoints), stack.Spans)
            .ShouldBe("Points counts the award: AwardPoints process (5 ms)");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_contract_two_rows_have_is_a_clash_when_either_names_no_service(int nameless)
    {
        JsonObject manifest = Loyalty();
        ((JsonArray)manifest["spans"]!).Add(Row(manifest).DeepClone());
        Row(manifest, nameless).Remove("service");

        ShouldRefuse(manifest, $"Span '{AwardPoints}' is labelled twice");
    }

    [Fact]
    public void A_span_names_a_manifest_service_whose_spans_carry_a_name()
    {
        JsonObject stranger = Loyalty();
        Row(stranger)["service"] = "ordering";
        ShouldRefuse(stranger, "names the service 'ordering', which is no service of this manifest");

        JsonObject nameless = Loyalty();
        Row(nameless)["service"] = "points";
        ShouldRefuse(nameless, "names the service 'points', which has no spanService");
    }
}
