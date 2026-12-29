using System.Text.Json;
using Admin.Host.Fakes;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Fakes;

public sealed class FakeOrdersTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void An_order_never_placed_is_the_bffs_404_and_an_empty_page()
    {
        FakeOrders orders = new(time);

        orders.Detail(FakeGateway.PlacedOrderId).ShouldBeNull();
        Items(orders.Page()).ShouldBeEmpty();
    }

    [Fact]
    public void A_placed_order_advances_one_step_at_a_time_to_delivered_and_stays_there()
    {
        FakeOrders orders = new(time);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();

        string[] seen = [.. Enumerable.Range(0, 5).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["placed", "confirmed", "dispatched", "delivered", "delivered"]);

        using JsonDocument delivered = JsonDocument.Parse(orders.Detail(id)!);
        JsonElement timeline = delivered.RootElement.GetProperty("timeline");
        timeline.GetProperty("cancelled").ValueKind.ShouldBe(JsonValueKind.Null);
        timeline.GetProperty("delivered").GetDateTimeOffset().ShouldBe(placed + (FakeOrders.Step * 3));
        delivered.RootElement.GetProperty("shipment").GetProperty("deliveredAt").GetDateTimeOffset()
            .ShouldBe(timeline.GetProperty("delivered").GetDateTimeOffset());
        delivered.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public void The_sagas_state_follows_the_same_moments_as_the_buyers_status_and_has_no_row_once_it_finalises()
    {
        FakeOrders orders = new(time);
        orders.Saga(FakeGateway.PlacedOrderId).ShouldBeNull();
        string id = orders.Place();

        (string Status, string? Saga)[] seen = [.. Enumerable.Range(0, 5).Select(_ =>
        {
            (string, string?) pair = (Status(orders.Detail(id)!), SagaState(orders, id));
            time.Advance(FakeOrders.Step);
            return pair;
        })];

        seen.ShouldBe(
        [
            ("placed", "AwaitingConfirmation"),
            ("confirmed", "Confirmed"),
            ("dispatched", null),
            ("delivered", null),
            ("delivered", null),
        ]);
    }

    [Fact]
    public void The_sagas_read_is_orderings_SagaStateView_with_the_instance_started_at_the_place()
    {
        FakeOrders orders = new(time);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();

        using JsonDocument saga = JsonDocument.Parse(orders.Saga(id)!);

        saga.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(
            [
                "orderId",
                "currentState",
                "startedAt",
                "stateEnteredAt",
                "cancelReason"
            ]);
        saga.RootElement.GetProperty("orderId").GetString().ShouldBe(id);
        saga.RootElement.GetProperty("startedAt").GetDateTimeOffset().ShouldBe(placed);
        saga.RootElement.GetProperty("cancelReason").ValueKind.ShouldBe(JsonValueKind.Null);
        saga.RootElement.GetProperty("stateEnteredAt").GetDateTimeOffset().ShouldBe(placed);

        time.Advance(FakeOrders.Step);
        using JsonDocument confirmed = JsonDocument.Parse(orders.Saga(id)!);

        confirmed.RootElement.GetProperty("currentState").GetString().ShouldBe("Confirmed");
        confirmed.RootElement.GetProperty("stateEnteredAt").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
    }

    [Fact]
    public void A_cancel_before_despatch_finalises_the_saga_as_it_cancels_the_order()
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        orders.Cancel(id);

        SagaState(orders, id).ShouldBe("AwaitingConfirmation");
        time.Advance(FakeOrders.Step);
        Status(orders.Detail(id)!).ShouldBe("cancelled");
        SagaState(orders, id).ShouldBeNull();
    }

    [Fact]
    public void An_order_scripted_to_end_for_stock_or_payment_waits_in_that_state_until_it_ends()
    {
        FakeOrders orders = new(time, new FakeStack { InventoryStopped = true, ShortWaits = true });
        string id = orders.Place();

        SagaState(orders, id).ShouldBe("AwaitingStock");
        time.Advance(FakeOrders.ShortStockWait);
        Status(orders.Detail(id)!).ShouldBe("out_of_stock");
        SagaState(orders, id).ShouldBeNull();
    }

    private static string? SagaState(FakeOrders orders, string id)
    {
        if (orders.Saga(id) is not { } body)
        {
            return null;
        }

        using JsonDocument saga = JsonDocument.Parse(body);

        return saga.RootElement.GetProperty("currentState").GetString();
    }

    [Fact]
    public void An_order_shows_the_price_and_product_the_script_published()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(10.01m, "Oak shelf");
        string id = orders.Place(product);

        using JsonDocument detail = JsonDocument.Parse(orders.Detail(id)!);
        detail.RootElement.GetProperty("total").GetProperty("amount").GetDecimal().ShouldBe(10.01m);
        JsonElement line = detail.RootElement.GetProperty("lines")[0];
        line.GetProperty("productId").GetString().ShouldBe(product);
        line.GetProperty("productName").GetString().ShouldBe("Oak shelf");
    }

    [Fact]
    public void The_detail_line_names_itself_by_one_id_for_as_long_as_the_order_lives()
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        Guid line = LineId(orders, id);

        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 2);

        line.ShouldNotBe(Guid.Empty);
        LineId(orders, id).ShouldBe(line);
        LineId(orders, orders.Place()).ShouldNotBe(line);
    }

    private static Guid LineId(FakeOrders orders, string id)
    {
        using JsonDocument detail = JsonDocument.Parse(orders.Detail(id)!);

        return detail.RootElement.GetProperty("lines")[0].GetProperty("lineId").GetGuid();
    }

    [Fact]
    public void A_cancel_before_despatch_ends_the_order_cancelled_and_nothing_follows_it()
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        orders.Cancel(id);

        string[] seen = [.. Enumerable.Range(0, 5).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["placed", "cancelled", "cancelled", "cancelled", "cancelled"]);

        using JsonDocument cancelled = JsonDocument.Parse(orders.Detail(id)!);
        JsonElement timeline = cancelled.RootElement.GetProperty("timeline");
        timeline.GetProperty("confirmed").ValueKind.ShouldBe(JsonValueKind.Null);
        timeline.GetProperty("dispatched").ValueKind.ShouldBe(JsonValueKind.Null);
        cancelled.RootElement.GetProperty("shipment").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void A_cancel_that_arrives_after_despatch_changes_nothing()
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        time.Advance(FakeOrders.Step * 2);
        orders.Cancel(id);

        string[] seen = [.. Enumerable.Range(0, 3).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["dispatched", "delivered", "delivered"]);
    }

    [Fact]
    public void A_cancel_after_despatch_is_refused_and_one_before_it_is_taken()
    {
        FakeOrders orders = new(time);
        string early = orders.Place();
        string late = orders.Place();
        orders.Cancel(early).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.Step * 2);

        orders.Cancel(late).ShouldBe(CancelOutcome.AlreadyShipped);
        orders.Cancel("0199a1b2-0000-7000-8000-0000000000ff").ShouldBe(CancelOutcome.Accepted);
    }

    [Fact]
    public void A_second_cancel_after_a_first_that_never_took_effect_is_refused_once_the_order_has_despatched()
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        time.Advance(FakeOrders.Step * 1.5);

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.Step);

        Status(orders.Detail(id)!).ShouldBe("dispatched");
        orders.Cancel(id).ShouldBe(CancelOutcome.AlreadyShipped);
    }

    [Fact]
    public void A_cancel_in_the_stock_wait_ends_the_order_cancelled_a_step_later_and_flags_the_unanswered_release()
    {
        FakeOrders orders = new(time, new FakeStack { InventoryStopped = true, ShortWaits = true });
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();
        time.Advance(FakeOrders.Step);

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);

        // Until the cancel takes effect the saga still reads the wait it was in.
        SagaState(orders, id).ShouldBe("AwaitingStock");
        time.Advance(FakeOrders.Step);
        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        read.RootElement.GetProperty("status").GetString().ShouldBe("cancelled");
        JsonElement timeline = read.RootElement.GetProperty("timeline");
        timeline.GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + (FakeOrders.Step * 2));
        read.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeFalse();
        orders.ReservedProduct(id).ShouldBeNull();

        time.Advance(FakeOrders.ShortReleaseWait);
        orders.ReviewFlags(id).ShouldHaveSingleItem().Reason.ShouldBe("stock_not_released");
        Status(orders.Detail(id)!).ShouldBe("cancelled");
    }

    [Theory]
    [InlineData(19.99, 0, "AwaitingStock", false)]
    [InlineData(10.01, 10, "AwaitingPayment", true)]
    public void A_cancel_before_a_scripted_end_ends_the_order_cancelled_and_not_as_scripted(
        double amount,
        int onHand,
        string waiting,
        bool reserved)
    {
        FakeOrders orders = new(time);
        string product = orders.Publish((decimal)amount);
        orders.Stock(product, onHand);
        string id = orders.Place(product);

        using (JsonDocument read = JsonDocument.Parse(orders.Detail(id)!))
        {
            read.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeTrue();
        }

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);

        SagaState(orders, id).ShouldBe(waiting);
        string[] seen = [.. Enumerable.Range(0, 3).Select(_ => Advance(orders, id))];
        seen.ShouldBe(["placed", "cancelled", "cancelled"]);
        (orders.ReservedProduct(id) is not null).ShouldBe(reserved);
        time.Advance(FakeOrders.NormalReleaseWait);
        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Fact]
    public void A_second_cancel_of_a_scripted_order_does_not_move_the_first()
    {
        FakeOrders orders = new(time, new FakeStack { InventoryStopped = true, ShortWaits = true });
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();
        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 0.5);

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.ShortStockWait);

        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        JsonElement timeline = read.RootElement.GetProperty("timeline");
        timeline.GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
    }

    [Fact]
    public void A_cancel_of_a_carrier_coded_order_the_fake_never_dispatched_is_taken_however_late()
    {
        FakeOrders orders = new(time);
        string id = orders.Place(postalCode: FakeOrders.StrangePostalCode);
        time.Advance(FakeOrders.Step * 2);

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.Step);

        Status(orders.Detail(id)!).ShouldBe("cancelled");
    }

    [Fact]
    public void A_stock_count_reads_back_for_a_published_product_and_for_the_recorded_one()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(19.99m);

        orders.OnHandOf(product).ShouldBeNull();
        orders.Stock(product, 5);
        orders.OnHandOf(product).ShouldBe(5);
        orders.OnHandOf(FakeGateway.StockedProductId).ShouldBeNull();
        orders.Stock(FakeGateway.StockedProductId, 0);
        orders.OnHandOf(FakeGateway.StockedProductId).ShouldBe(0);
        orders.OnHandOf("0199a1b2-0000-7000-8000-0000000000ff").ShouldBeNull();
    }

    [Fact]
    public void An_order_placed_with_inventory_stopped_ends_out_of_stock_only_when_the_sagas_stock_wait_lapses()
    {
        FakeStack stack = new() { InventoryStopped = true, ShortWaits = true };
        FakeOrders orders = new(time, stack);
        string id = orders.Place();

        Status(orders.Detail(id)!).ShouldBe("placed");
        time.Advance(FakeOrders.ShortStockWait - TimeSpan.FromTicks(1));
        Status(orders.Detail(id)!).ShouldBe("placed");
        time.Advance(TimeSpan.FromTicks(1));
        Status(orders.Detail(id)!).ShouldBe("out_of_stock");
    }

    [Fact]
    public void Without_the_short_waits_the_same_order_is_still_waiting_when_a_watch_gives_up()
    {
        FakeOrders orders = new(time, new FakeStack { InventoryStopped = true });
        string id = orders.Place();

        time.Advance(TimeSpan.FromMinutes(2));

        Status(orders.Detail(id)!).ShouldBe("placed");
    }

    [Fact]
    public void An_order_that_totals_dot_09_is_declined_by_the_payment_wait_and_not_before_it()
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string product = orders.Publish(10.09m);
        orders.Stock(product, 10);
        string id = orders.Place(product);

        time.Advance(FakeOrders.ShortPaymentWait - TimeSpan.FromTicks(1));
        Status(orders.Detail(id)!).ShouldBe("placed");
        time.Advance(TimeSpan.FromTicks(1));
        Status(orders.Detail(id)!).ShouldBe("declined");

        // Without the override the same total waits the minutes the real payment wait is.
        FakeOrders normal = new(time, new FakeStack());
        string stocked = normal.Publish(10.09m);
        normal.Stock(stocked, 10);
        string waiting = normal.Place(stocked);
        time.Advance(TimeSpan.FromMinutes(2));
        Status(normal.Detail(waiting)!).ShouldBe("placed");
    }

    [Fact]
    public void An_order_to_SIM_STRANGE_is_flagged_not_despatched_once_the_despatch_wait_lapses_and_not_before()
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string id = orders.Place(postalCode: FakeOrders.StrangePostalCode);

        time.Advance(FakeOrders.ShortDespatchWait - TimeSpan.FromTicks(1));
        orders.ReviewFlags(id).ShouldBeEmpty();

        time.Advance(TimeSpan.FromTicks(1));
        (string Reason, DateTimeOffset At) flag = orders.ReviewFlags(id).ShouldHaveSingleItem();
        flag.Reason.ShouldBe("not_despatched");
        flag.At.ShouldBe(time.GetUtcNow());

        // The order read is what it was: confirmed, never despatched.
        Status(orders.Detail(id)!).ShouldBe("confirmed");
    }

    private static string PlaceWaitingOrder(FakeOrders orders)
    {
        string product = orders.Publish(10.09m);
        orders.Stock(product, 10);

        return orders.Place(product);
    }

    [Fact]
    public void A_cancel_of_a_waiting_dot_09_order_with_inventory_stopped_after_it_is_flagged_once_the_release_wait_lapses()
    {
        FakeStack stack = new() { ShortWaits = true };
        FakeOrders orders = new(time, stack);
        string id = PlaceWaitingOrder(orders);
        time.Advance(FakeOrders.Step);
        stack.InventoryStopped = true;

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.Step);

        // The release wait runs from the cancel, so the order reads cancelled well before the flag lands.
        Status(orders.Detail(id)!).ShouldBe("cancelled");
        time.Advance(FakeOrders.ShortReleaseWait - FakeOrders.Step - TimeSpan.FromTicks(1));
        orders.ReviewFlags(id).ShouldBeEmpty();
        time.Advance(TimeSpan.FromTicks(1));
        (string Reason, DateTimeOffset At) flag = orders.ReviewFlags(id).ShouldHaveSingleItem();
        flag.Reason.ShouldBe("stock_not_released");
        Status(orders.Detail(id)!).ShouldBe("cancelled");
    }

    [Fact]
    public void A_cancel_of_a_waiting_dot_09_order_with_inventory_up_is_cancelled_and_never_flagged()
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string id = PlaceWaitingOrder(orders);
        time.Advance(FakeOrders.Step);

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.ShortReleaseWait * 3);

        Status(orders.Detail(id)!).ShouldBe("cancelled");
        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Fact]
    public void A_cancel_after_the_payment_wait_has_lapsed_finds_the_order_declined_and_changes_nothing()
    {
        FakeStack stack = new() { ShortWaits = true, InventoryStopped = false };
        FakeOrders orders = new(time, stack);
        string id = PlaceWaitingOrder(orders);
        time.Advance(FakeOrders.ShortPaymentWait);
        stack.InventoryStopped = true;

        orders.Cancel(id);
        time.Advance(FakeOrders.ShortReleaseWait * 3);

        Status(orders.Detail(id)!).ShouldBe("declined");
        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Fact]
    public void Without_the_override_the_release_wait_is_ten_minutes_and_no_flag_lands_before_it()
    {
        FakeStack stack = new();
        FakeOrders orders = new(time, stack);
        string id = PlaceWaitingOrder(orders);
        time.Advance(FakeOrders.Step);
        stack.InventoryStopped = true;
        orders.Cancel(id);

        time.Advance(TimeSpan.FromMinutes(9));
        orders.ReviewFlags(id).ShouldBeEmpty();
        time.Advance(TimeSpan.FromMinutes(2));
        orders.ReviewFlags(id).ShouldHaveSingleItem().Reason.ShouldBe("stock_not_released");
    }

    [Fact]
    public void A_reservation_is_held_for_an_order_whose_stock_reserved_and_for_no_other()
    {
        FakeStack stack = new() { ShortWaits = true };
        FakeOrders orders = new(time, stack);
        string reserved = PlaceWaitingOrder(orders);
        string unstocked = orders.Place(orders.Publish(19.99m));
        string product = orders.Publish(19.99m);
        orders.Stock(product, 0);
        string refused = orders.Place(product);

        orders.ReservedProduct(reserved).ShouldNotBeNull();
        orders.ReservedProduct(unstocked).ShouldBeNull();
        orders.ReservedProduct(refused).ShouldBeNull();
        orders.ReservedProduct("0199a1b2-0000-7000-8000-0000000000ff").ShouldBeNull();
    }

    [Fact]
    public void A_cancel_before_the_despatch_wait_lapses_ends_it_and_no_not_despatched_flag_lands()
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string id = orders.Place(postalCode: FakeOrders.StrangePostalCode);

        time.Advance(FakeOrders.Step);
        orders.Cancel(id);
        time.Advance(FakeOrders.ShortDespatchWait * 2);

        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("SIM-STRANGE")]
    [InlineData("SIM-DOWN")]
    public void An_order_scripted_to_end_before_it_is_confirmed_is_never_taken_to_the_carrier(string code)
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string product = orders.Publish(19.99m);
        orders.Stock(product, 0);
        string id = orders.Place(product, code);

        time.Advance(FakeOrders.ShortDespatchWait * 4);

        orders.ReviewFlags(id).ShouldBeEmpty();
        Log(orders, code).ShouldBeEmpty();
    }

    [Fact]
    public void Without_the_override_the_despatch_wait_is_days_and_no_flag_lands_within_an_hour()
    {
        FakeOrders orders = new(time, new FakeStack());
        string id = orders.Place(postalCode: FakeOrders.StrangePostalCode);

        time.Advance(TimeSpan.FromHours(1));

        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("SIM-REFUSED")]
    [InlineData("SIM-DOWN")]
    [InlineData("SIM-SLOW")]
    [InlineData("SIM-TRANSIT")]
    [InlineData(null)]
    public void An_order_to_any_other_code_is_never_flagged(string? code)
    {
        FakeOrders orders = new(time, new FakeStack { ShortWaits = true });
        string id = orders.Place(postalCode: code);

        time.Advance(TimeSpan.FromDays(4));

        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Fact]
    public void An_order_the_fake_never_placed_has_no_flags()
    {
        new FakeOrders(time).ReviewFlags(FakeGateway.PlacedOrderId).ShouldBeEmpty();
    }

    private static JsonElement[] Log(FakeOrders orders, string code, bool polls = false) =>
        [.. JsonDocument.Parse(orders.CarrierLog(code, polls)).RootElement.EnumerateArray().Select(e => e.Clone())];

    [Theory]
    [InlineData("SIM-REFUSED", 422, 1)]
    [InlineData("SIM-DOWN", 503, 7)]
    [InlineData("SIM-SLOW", 201, 4)]
    [InlineData("SIM-STRANGE", 201, 1)]
    public void An_order_to_a_carrier_code_leaves_the_bookings_the_simulator_logs_for_it(
        string code,
        int status,
        int bookings)
    {
        FakeOrders orders = new(time);
        DateTimeOffset placed = time.GetUtcNow();
        orders.Place(postalCode: code);
        time.Advance(FakeOrders.Step * 8);

        JsonElement[] log = Log(orders, code);

        log.ShouldNotBeEmpty();
        log.ShouldAllBe(e => e.GetProperty("Response").GetProperty("StatusCode").GetInt32() == status);
        log.ShouldAllBe(e => e.GetProperty("Request").GetProperty("Method").GetString() == "POST" && e.GetProperty("Request").GetProperty("Path").GetString() == "/v1/shipments");
        log.ShouldAllBe(e => e.GetProperty("Request").GetProperty("DateTime").GetDateTimeOffset() > placed);
        log.Select(e => JsonDocument.Parse(e.GetProperty("Request").GetProperty("Body").GetString()!).RootElement.GetProperty("shipmentId").GetString())
            .Distinct().Count().ShouldBe(1);
        log.Length.ShouldBe(bookings);
    }

    [Fact]
    public void A_down_or_slow_booking_is_repeated_and_a_refused_one_is_not()
    {
        FakeOrders orders = new(time);
        orders.Place(postalCode: "SIM-DOWN");
        orders.Place(postalCode: "SIM-SLOW");
        time.Advance(FakeOrders.Step * 10);

        Log(orders, "SIM-DOWN").Length.ShouldBeGreaterThan(2);
        Log(orders, "SIM-SLOW").Length.ShouldBeGreaterThan(2);
    }

    [Fact]
    public void A_later_order_to_a_code_is_logged_after_an_earlier_one_has_filled_its_share_of_the_log()
    {
        FakeOrders orders = new(time);
        orders.Place(postalCode: "SIM-DOWN");
        time.Advance(FakeOrders.Step * 40);
        Log(orders, "SIM-DOWN").Length.ShouldBe(20);

        DateTimeOffset second = time.GetUtcNow();
        orders.Place(postalCode: "SIM-DOWN");
        time.Advance(FakeOrders.Step * 8);

        JsonElement[] mine = [.. Log(orders, "SIM-DOWN").Where(e => e.GetProperty("Request").GetProperty("DateTime").GetDateTimeOffset() >= second)];
        mine.Length.ShouldBeGreaterThan(2);
    }

    [Fact]
    public void The_log_keeps_only_the_newest_orders_to_a_code_so_a_long_lived_host_answers_small()
    {
        FakeOrders orders = new(time);
        List<DateTimeOffset> placedAt = [];

        for (int i = 0; i < 8; i++)
        {
            placedAt.Add(time.GetUtcNow());
            orders.Place(postalCode: "SIM-REFUSED");
            time.Advance(FakeOrders.Step * 3);
        }

        // Each SIM-REFUSED order is booked once, after it was placed, so the five newest orders are the ones whose
        // bookings all fall at or after the fourth placement; keeping the oldest five would log the first three too.
        JsonElement[] log = Log(orders, "SIM-REFUSED");
        log.Length.ShouldBe(5);
        log.ShouldAllBe(e => e.GetProperty("Request").GetProperty("DateTime").GetDateTimeOffset() >= placedAt[3]);
    }

    [Fact]
    public void A_strange_parcel_is_booked_once_and_its_feed_is_polled_again_and_again()
    {
        FakeOrders orders = new(time);
        string id = orders.Place(postalCode: "SIM-STRANGE");
        time.Advance(FakeOrders.Step * 12);

        JsonElement[] polls = Log(orders, "SIM-STRANGE", polls: true);

        polls.Length.ShouldBeGreaterThan(2);
        polls.ShouldAllBe(e => e.GetProperty("Request").GetProperty("Path").GetString() == $"/v1/shipments/crr_SIM-STRANGE-{id}/events");
        polls.ShouldAllBe(e => e.GetProperty("Response").GetProperty("StatusCode").GetInt32() == 200);
        Log(orders, "SIM-DOWN").ShouldBeEmpty();
    }

    [Fact]
    public void A_strange_feed_is_served_at_its_own_orders_path_and_asked_for_by_it()
    {
        FakeOrders orders = new(time);
        string first = orders.Place(postalCode: "SIM-STRANGE");
        string second = orders.Place(postalCode: "SIM-STRANGE");
        time.Advance(FakeOrders.Step * 12);

        JsonElement[] polls = [.. JsonDocument.Parse(orders.CarrierLog("SIM-STRANGE", polls: true, onlyOrder: first)).RootElement.EnumerateArray().Select(e => e.Clone())];

        polls.ShouldNotBeEmpty();
        polls.ShouldAllBe(e => e.GetProperty("Request").GetProperty("Path").GetString() == $"/v1/shipments/crr_SIM-STRANGE-{first}/events");
        Log(orders, "SIM-STRANGE", polls: true).Select(e => e.GetProperty("Request").GetProperty("Path").GetString()).ShouldContain($"/v1/shipments/crr_SIM-STRANGE-{second}/events");
    }

    [Fact]
    public void Nothing_is_logged_before_the_carrier_is_asked_and_an_order_to_a_carrier_code_stays_confirmed()
    {
        FakeOrders orders = new(time);
        string id = orders.Place(postalCode: "SIM-DOWN");

        Log(orders, "SIM-DOWN").ShouldBeEmpty();
        time.Advance(FakeOrders.Step * 30);

        Status(orders.Detail(id)!).ShouldBe("confirmed");
        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        read.RootElement.GetProperty("timeline").GetProperty("dispatched").ValueKind.ShouldBe(JsonValueKind.Null);
        read.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public void An_order_to_the_in_transit_postal_code_is_collected_and_never_delivered()
    {
        FakeOrders orders = new(time);
        string id = orders.Place(postalCode: FakeOrders.InTransitPostalCode);

        string[] seen = [.. Enumerable.Range(0, 5).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["placed", "confirmed", "dispatched", "dispatched", "dispatched"]);
        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        read.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeFalse();
        read.RootElement.GetProperty("timeline").GetProperty("delivered").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void A_cancel_of_an_in_transit_order_is_refused_and_changes_nothing()
    {
        FakeOrders orders = new(time);
        string id = orders.Place(postalCode: FakeOrders.InTransitPostalCode);
        time.Advance(FakeOrders.Step * 3);

        orders.Cancel(id).ShouldBe(CancelOutcome.AlreadyShipped);

        Status(orders.Detail(id)!).ShouldBe("dispatched");
    }

    [Fact]
    public void A_cancel_a_tick_before_the_confirmation_turns_into_a_cancellation_just_before_despatch()
    {
        FakeOrders orders = new(time);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();
        time.Advance(FakeOrders.Step - TimeSpan.FromTicks(1));
        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 4);

        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        JsonElement timeline = read.RootElement.GetProperty("timeline");

        read.RootElement.GetProperty("status").GetString().ShouldBe("cancelled");
        timeline.GetProperty("confirmed").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
        timeline.GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + (FakeOrders.Step * 2) - TimeSpan.FromTicks(1));
        timeline.GetProperty("dispatched").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void A_cancel_that_would_take_effect_at_or_after_despatch_never_does(double stepsAfterPlace)
    {
        FakeOrders orders = new(time);
        string id = orders.Place();
        time.Advance(FakeOrders.Step * stepsAfterPlace);
        orders.Cancel(id);

        string[] seen = [.. Enumerable.Range(0, 4).Select(_ => Advance(orders, id))];

        seen.ShouldNotContain("cancelled");
        seen[^1].ShouldBe("delivered");
        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        read.RootElement.GetProperty("timeline").GetProperty("cancelled").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void A_second_cancel_does_not_move_the_first_so_a_cancelled_order_stays_cancelled()
    {
        FakeOrders orders = new(time);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place();
        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 1.5);
        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 4);

        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);

        read.RootElement.GetProperty("status").GetString().ShouldBe("cancelled");
        read.RootElement.GetProperty("timeline").GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
    }

    [Fact]
    public void The_first_order_is_the_recorded_id_and_each_later_one_its_own_watched_apart()
    {
        FakeOrders orders = new(time);

        string first = orders.Place();
        string second = orders.Place();
        orders.Cancel(second);
        orders.Cancel("0199a1b2-0000-7000-8000-0000000000ff");
        time.Advance(FakeOrders.Step * 3);

        first.ShouldBe(FakeGateway.PlacedOrderId);
        second.ShouldNotBe(first);
        Guid.TryParse(second, out _).ShouldBeTrue();
        Status(orders.Detail(first)!).ShouldBe("delivered");
        Status(orders.Detail(second)!).ShouldBe("cancelled");
        orders.Detail("0199a1b2-0000-7000-8000-0000000000ff").ShouldBeNull();
    }

    [Fact]
    public void The_page_lists_every_order_newest_first_as_summaries()
    {
        FakeOrders orders = new(time);
        string first = orders.Place();
        time.Advance(FakeOrders.Step);
        string second = orders.Place();

        JsonElement[] items = Items(orders.Page());

        items.Select(i => i.GetProperty("orderId").GetString()).ShouldBe([second, first]);
        items[0].TryGetProperty("payment", out _).ShouldBeFalse();
        items[0].GetProperty("lines")[0].TryGetProperty("quantity", out _).ShouldBeFalse();
    }

    [Fact]
    public void A_product_published_at_a_declined_amount_ends_its_order_declined_with_nothing_confirmed()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(10.01m);
        orders.Stock(product, 10);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place(product);

        string[] seen = [.. Enumerable.Range(0, 4).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["placed", "declined", "declined", "declined"]);
        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        JsonElement timeline = read.RootElement.GetProperty("timeline");
        timeline.GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
        timeline.GetProperty("confirmed").ValueKind.ShouldBe(JsonValueKind.Null);
        read.RootElement.GetProperty("payment").ValueKind.ShouldBe(JsonValueKind.Null);
        read.RootElement.GetProperty("cancellable").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public void A_declined_amount_ends_the_order_declined_when_the_stock_is_exactly_one()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(10.01m);
        orders.Stock(product, 1);
        string id = orders.Place(product);
        time.Advance(FakeOrders.Step);

        Status(orders.Detail(id)!).ShouldBe("declined");
    }

    // run-locally.md: a product published a moment ago has no count in Inventory, not a zero, and its reservation fails.
    // A script that does not stock its product passed against the fake and failed on a stack until the fake said so too.
    [Fact]
    public void A_product_nobody_stocked_ends_its_order_out_of_stock()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(19.99m);
        string id = orders.Place(product);
        time.Advance(FakeOrders.Step);

        Status(orders.Detail(id)!).ShouldBe("out_of_stock");
    }

    [Fact]
    public void A_product_with_no_stock_ends_its_order_out_of_stock_even_at_a_declined_amount()
    {
        FakeOrders orders = new(time);
        string product = orders.Publish(10.01m);
        orders.Stock(product, 0);
        string id = orders.Place(product);

        string[] seen = [.. Enumerable.Range(0, 3).Select(_ => Advance(orders, id))];

        seen.ShouldBe(["placed", "out_of_stock", "out_of_stock"]);
    }

    [Fact]
    public void A_cancel_after_a_scripted_end_is_accepted_and_changes_nothing()
    {
        FakeStack stack = new();
        FakeOrders orders = new(time, stack);
        string product = orders.Publish(19.99m);
        orders.Stock(product, 0);
        DateTimeOffset placed = time.GetUtcNow();
        string id = orders.Place(product);
        time.Advance(FakeOrders.Step);
        stack.InventoryStopped = true;

        orders.Cancel(id).ShouldBe(CancelOutcome.Accepted);
        time.Advance(FakeOrders.NormalReleaseWait * 2);

        using JsonDocument read = JsonDocument.Parse(orders.Detail(id)!);
        read.RootElement.GetProperty("status").GetString().ShouldBe("out_of_stock");
        JsonElement timeline = read.RootElement.GetProperty("timeline");
        timeline.GetProperty("cancelled").GetDateTimeOffset().ShouldBe(placed + FakeOrders.Step);
        orders.ReviewFlags(id).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(19.99, 10)]
    [InlineData(19.99, 1)]
    [InlineData(10.02, 10)]
    [InlineData(19.019, 10)]
    [InlineData(1e27, 10)]
    public void A_product_the_script_does_not_name_takes_the_happy_path(double amount, int onHand)
    {
        FakeOrders orders = new(time);
        string product = orders.Publish((decimal)amount);
        orders.Stock(product, onHand);
        string id = orders.Place(product);
        time.Advance(FakeOrders.Step * 3);

        Status(orders.Detail(id)!).ShouldBe("delivered");
    }

    [Fact]
    public void A_product_the_fake_never_published_is_not_scripted_and_its_stock_write_is_ignored()
    {
        FakeOrders orders = new(time);
        orders.Stock(FakeGateway.StockedProductId, 0);
        string id = orders.Place(FakeGateway.StockedProductId);
        time.Advance(FakeOrders.Step * 3);

        Status(orders.Detail(id)!).ShouldBe("delivered");
    }

    [Fact]
    public void The_first_product_is_the_recorded_id_and_each_later_one_its_own()
    {
        FakeOrders orders = new(time);

        string first = orders.Publish(19.99m);
        string second = orders.Publish(10.01m);

        first.ShouldBe(FakeGateway.PublishedProductId);
        second.ShouldNotBe(first);
        Guid.TryParse(second, out _).ShouldBeTrue();
    }

    /// <summary>The status now, then one step on.</summary>
    private string Advance(FakeOrders orders, string id)
    {
        string status = Status(orders.Detail(id)!);
        time.Advance(FakeOrders.Step);
        return status;
    }

    private static string Status(string detail)
    {
        using JsonDocument document = JsonDocument.Parse(detail);
        return document.RootElement.GetProperty("status").GetString()!;
    }

    private static JsonElement[] Items(string page)
    {
        using JsonDocument document = JsonDocument.Parse(page);
        return [.. document.RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone())];
    }
}
