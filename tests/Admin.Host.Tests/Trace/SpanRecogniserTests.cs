using Admin.Host.Telemetry;
using Admin.Host.Trace;
using Shouldly;

namespace Admin.Host.Tests.Trace;

public sealed class SpanRecogniserTests
{
    /// <summary>Attributes are written as <c>key=value</c> pairs joined by <c>;</c> so a theory row stays serializable.</summary>
    private static TempoSpan Span(string name, string kind, string attributes, bool failed = false)
    {
        Dictionary<string, string> parsed = [];

        foreach (string pair in attributes.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = pair.Split('=', 2);
            parsed[parts[0]] = parts.Length == 2 ? parts[1] : "";
        }

        return new TempoSpan(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1",
            "00f067aa0ba902b7",
            null,
            "Catalog.Api",
            name,
            kind,
            DateTimeOffset.UnixEpoch,
            TimeSpan.FromMilliseconds(5),
            parsed,
            failed);
    }

    private static TraceEventKind Kind(TempoSpan span) => SpanRecogniser.Kind(span, SpanRecogniser.Table);

    private static string Describe(TempoSpan span) => SpanRecogniser.Describe(span, SpanRecogniser.Table);

    public static TheoryData<string, string, string, TraceEventKind> Rules => new()
    {
        { "GET /api/v1/products", "SPAN_KIND_SERVER", "http.route=/api/v1/products", TraceEventKind.HttpIn },
        {
            "catalog-events send",
            "SPAN_KIND_PRODUCER",
            "messaging.system=rabbitmq;messaging.operation=publish",
            TraceEventKind.Publish
        },
        {
            "inventory-commands send",
            "SPAN_KIND_PRODUCER",
            "messaging.system=rabbitmq;messaging.operation=send",
            TraceEventKind.Publish
        },
        {
            "OrderFulfilmentSaga process",
            "SPAN_KIND_CONSUMER",
            "messaging.operation=process;messaging.masstransit.saga_id=1b2c",
            TraceEventKind.Saga
        },
        {
            "ReserveStock process",
            "SPAN_KIND_CONSUMER",
            $"messaging.operation=process;messaging.masstransit.message_types={SpanRecogniser.ReserveStockUrn}",
            TraceEventKind.Consume
        },
        {
            "ordering-catalog-events receive",
            "SPAN_KIND_CONSUMER",
            "messaging.operation=receive",
            TraceEventKind.Consume
        },
        { "ProductCreated process", "SPAN_KIND_CONSUMER", "messaging.operation=process", TraceEventKind.Consume },
        { "ordering-catalog-events", "SPAN_KIND_CONSUMER", "messaging.system=rabbitmq", TraceEventKind.Consume },
        {
            "INSERT catalog",
            "SPAN_KIND_CLIENT",
            "db.system=mssql;db.statement=INSERT INTO dbo.OutboxMessages",
            TraceEventKind.Outbox
        },
        { "catalog.dbo.OutboxMessages", "SPAN_KIND_CLIENT", "db.system=mssql", TraceEventKind.Outbox },
        {
            "INSERT catalog",
            "SPAN_KIND_CLIENT",
            "db.system.name=mssql;db.collection.name=OutboxMessages",
            TraceEventKind.Outbox
        },
        {
            "SELECT catalog",
            "SPAN_KIND_CLIENT",
            "db.system=mssql;db.statement=SELECT * FROM dbo.Products",
            TraceEventKind.Span
        },
        // A span that said which table it touched is taken at its word, whatever it happens to be called.
        {
            "catalog.dbo.OutboxMessages",
            "SPAN_KIND_CLIENT",
            "db.system=mssql;db.statement=SELECT * FROM dbo.Products",
            TraceEventKind.Span
        },
        { "GET /health", "SPAN_KIND_SERVER", "http.request.method=GET", TraceEventKind.Span },
        { "something nobody has instrumented yet", "SPAN_KIND_INTERNAL", "", TraceEventKind.Span },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void A_span_is_recognised_by_its_attributes_not_its_name(
        string name,
        string kind,
        string attributes,
        TraceEventKind expected) =>
        Kind(Span(name, kind, attributes)).ShouldBe(expected);

    [Fact]
    public void A_failed_span_is_an_error_even_when_a_later_rule_would_also_match()
    {
        TempoSpan failed = Span("GET /api/v1/products", "SPAN_KIND_SERVER", "http.route=/api/v1/products", failed: true);

        Kind(failed).ShouldBe(TraceEventKind.Error);
        SpanRecogniser.Table[0].Kind.ShouldBe(TraceEventKind.Error);
    }

    [Fact]
    public void The_first_matching_rule_wins_so_a_publish_is_never_read_as_a_bare_consumer_span()
    {
        TempoSpan publish = Span(
            "catalog-events send",
            "SPAN_KIND_CONSUMER",
            "messaging.system=rabbitmq;messaging.operation=publish");

        Kind(publish).ShouldBe(TraceEventKind.Publish);
    }

    [Fact]
    public void An_unrecognised_span_is_shown_as_a_plain_span_rather_than_throwing()
    {
        TempoSpan unknown = Span("", "", "");

        Should.NotThrow(() => Kind(unknown)).ShouldBe(TraceEventKind.Span);
    }

    /// <summary>
    /// The kind alone cannot tell these rows from the plain consume row, which also says Consume; the label is what
    /// each row adds, so the label is what is asserted.
    /// </summary>
    [Theory]
    [InlineData(SpanRecogniser.ReserveStockUrn, "Inventory reserves stock: Step process (5 ms)")]
    [InlineData(SpanRecogniser.AuthorisePaymentUrn, "Payments authorises the payment: Step process (5 ms)")]
    [InlineData("urn:message:Common.Contracts.Inventory.V1:ReleaseStock", "Step process (5 ms)")]
    public void Each_command_row_names_its_step_by_the_contract_it_processes(string urn, string expected)
    {
        TempoSpan span = Span(
            "Step process",
            "SPAN_KIND_CONSUMER",
            $"messaging.operation=process;messaging.masstransit.message_types={urn}");

        Describe(span).ShouldBe(expected);
    }

    /// <summary>
    /// The closing sentence asks whether the timeline reached a consume, and a consume that threw is shown as an error:
    /// it is the case people trace most, so the question is asked of the span, not of its row.
    /// </summary>
    [Fact]
    public void A_failed_consume_is_shown_as_an_error_and_is_still_the_consuming_side()
    {
        TempoSpan failed = Span(
            "ReserveStock process",
            "SPAN_KIND_CONSUMER",
            $"messaging.operation=process;messaging.masstransit.message_types={SpanRecogniser.ReserveStockUrn}",
            failed: true);
        TempoSpan send = Span(
            "inventory-commands send",
            "SPAN_KIND_PRODUCER",
            "messaging.system=rabbitmq;messaging.operation=send");

        Kind(failed).ShouldBe(TraceEventKind.Error);
        SpanRecogniser.IsConsumeSide(failed).ShouldBeTrue();
        SpanRecogniser.IsConsumeSide(send).ShouldBeFalse();
    }

    [Fact]
    public void A_saga_step_without_its_states_is_still_named_and_says_no_transition_it_did_not_read()
    {
        TempoSpan span = Span(
            "OrderFulfilmentSaga process",
            "SPAN_KIND_CONSUMER",
            "messaging.operation=process;messaging.masstransit.saga_id=1b2c");

        Describe(span).ShouldBe("Ordering's fulfilment saga: OrderFulfilmentSaga process (5 ms)");
    }

    [Fact]
    public void Shippings_consume_of_an_order_packed_is_the_despatch_and_another_services_is_a_plain_consume()
    {
        TempoSpan packed = Span(
            "OrderPacked process",
            "SPAN_KIND_CONSUMER",
            $"messaging.operation=process;messaging.masstransit.message_types={SpanRecogniser.OrderPackedUrn}");
        TempoSpan Packed(string service) => packed with { Service = service };

        Describe(Packed(SpanRecogniser.ShippingService))
            .ShouldBe("Shipping despatches the order: OrderPacked process (5 ms)");
        Describe(Packed("Loyalty.Worker")).ShouldBe("OrderPacked process (5 ms)");
        Kind(Packed("Loyalty.Worker")).ShouldBe(TraceEventKind.Consume);
    }

    [Fact]
    public void Every_rule_says_why_it_exists_so_a_renamed_span_is_a_one_line_change()
    {
        SpanRecogniser.Table.ShouldAllBe(rule => rule.Why.Length > 20);
        SpanRecogniser.Table.Length.ShouldBe(10);
    }

    [Fact]
    public void An_adopters_row_labels_its_contracts_process_span_and_only_its_services_where_it_names_one()
    {
        const string Urn = "urn:message:Loyalty.Contracts:AwardPoints";
        SpanRule any = SpanRecogniser.Consumes(Urn, null, "Loyalty awards the points", "The consumer of AwardPoints.");
        SpanRule own = SpanRecogniser.Consumes(Urn, "Loyalty.Worker", "Loyalty awards the points", "Its consumer.");
        TempoSpan award = Span(
            "AwardPoints process",
            "SPAN_KIND_CONSUMER",
            $"messaging.operation=process;messaging.masstransit.message_types={SpanRecogniser.ReserveStockUrn},{Urn}");

        SpanRecogniser.Describe(award, [any]).ShouldBe("Loyalty awards the points: AwardPoints process (5 ms)");
        SpanRecogniser.Describe(award with { Service = "Loyalty.Worker" }, [own])
            .ShouldBe("Loyalty awards the points: AwardPoints process (5 ms)");
        SpanRecogniser.Recognise(award, [own]).ShouldBeNull();
        SpanRecogniser.Recognise(award with { Attributes = new Dictionary<string, string>() }, [any]).ShouldBeNull();
        SpanRecogniser.Kind(award, [any]).ShouldBe(TraceEventKind.Consume);
    }

    [Fact]
    public void A_contract_a_labelled_platform_row_takes_from_any_platform_service_is_the_platforms()
    {
        SpanRecogniser.PlatformLabels(SpanRecogniser.ReserveStockUrn).ShouldBeTrue();
        SpanRecogniser.PlatformLabels(SpanRecogniser.AuthorisePaymentUrn).ShouldBeTrue();
        SpanRecogniser.PlatformLabels(SpanRecogniser.OrderPackedUrn).ShouldBeTrue("Shipping's row takes it");
        SpanRecogniser.PlatformLabels("urn:message:Common.Contracts.Inventory.V1:ReleaseStock").ShouldBeFalse();
        SpanRecogniser.PlatformLabels("urn:message:Loyalty.Contracts:AwardPoints").ShouldBeFalse();
    }
}
