using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Admin.Host.Fakes;
using Admin.Host.Tests.Identity;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Fakes;

/// <summary>
/// The fake gateway applies the route policy before the destination matches its own routes, as the platform does, so
/// a path the fake does not model answers what the gateway would.
/// </summary>
public sealed class FakeGatewayPolicyTests
{
    private const string Origin = "http://gateway.test";
    private const string ActionPath = $"/api/v1/payments/{FakeGateway.PlacedOrderId}/action";
    private const string RefundPath = $"/api/v1/payments/{FakeGateway.PlacedOrderId}/refunds";
    private const string RefundGuid = "0199b0c4-2f6e-7c11-8a4d-6e1f3a5b7c9d";
    private const string RefundId = $"\"refundId\":\"{RefundGuid}\"";
    private const string Line = $$"""{"lineId":"{{RefundGuid}}","quantity":2,"amount":12.50}""";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeOrders orders;

    public FakeGatewayPolicyTests() => orders = new(time);

    [Fact]
    public async Task A_cancel_of_an_order_the_carrier_collected_is_the_422_the_platform_gave()
    {
        using HttpRequestMessage place = new(HttpMethod.Post, Origin + "/api/v1/orders")
        {
            Content = new StringContent("""{"items":[{"productId":"0199a1b2-0000-7000-8000-000000000001","quantity":1}],"shippingAddress":{"postalCode":"SIM-TRANSIT"}}"""),
        };
        place.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["orders:write"]"""));
        using HttpResponseMessage placed = FakeGateway.Send(place, orders);
        string id = (await placed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Trim('"');
        time.Advance(FakeOrders.Step * 3);

        using HttpRequestMessage cancel = new(HttpMethod.Post, $"{Origin}/api/v1/orders/{id}/cancel")
        {
            Content = new StringContent("{}"),
        };
        cancel.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["orders:cancel"]"""));
        using HttpResponseMessage response = FakeGateway.Send(cancel, orders);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("order.already_shipped");
    }

    // Every recorded problem body is typed as the platform types it, not as plain JSON.
    [Fact]
    public async Task An_order_read_the_bff_holds_no_row_for_is_typed_as_a_problem()
    {
        using HttpRequestMessage read = new(HttpMethod.Get, $"{Origin}/bff/v1/orders/{Guid.Empty}");
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("[]"));
        using HttpResponseMessage response = FakeGateway.Send(read, orders);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("order.not_found");
    }

    private (HttpStatusCode Status, string Body) ReadReservation(string orderId)
    {
        using HttpRequestMessage read = new(HttpMethod.Get, $"{Origin}/api/v1/inventory/reservations/{orderId}");
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["inventory:admin"]"""));
        using HttpResponseMessage response = FakeGateway.Send(read, orders);

        return (
            response.StatusCode,
            response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult());
    }

    private string? Read(string path)
    {
        using HttpRequestMessage read = new(HttpMethod.Get, $"{Origin}{path}");
        read.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Jwt("""["inventory:admin","payments:admin"]"""));
        using HttpResponseMessage response = FakeGateway.Send(read, orders);

        return response.StatusCode == HttpStatusCode.OK
            ? response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult()
            : null;
    }

    [Fact]
    public void Each_product_the_listing_holds_reads_by_its_id()
    {
        Read("/api/v1/catalog/products/0199a1b2-0000-7000-8000-00000000000a")
            .ShouldNotBeNull()
            .ShouldContain("Walnut desk");
        Read("/api/v1/catalog/products/0199a1b2-0000-7000-8000-00000000000b")
            .ShouldNotBeNull()
            .ShouldContain("Oak shelf");
        Read("/api/v1/catalog/products/0199a1b2-0000-7000-8000-0000000000ff").ShouldBeNull();
    }

    [Fact]
    public void A_products_publish_time_is_the_publishs_and_not_the_reads()
    {
        string id = orders.Publish(10m);
        string first = Read($"/api/v1/catalog/products/{id}").ShouldNotBeNull();

        time.Advance(TimeSpan.FromMinutes(1));

        Read($"/api/v1/catalog/products/{id}").ShouldBe(first);
    }

    [Fact]
    public void The_recorded_reservation_and_payment_are_read_only_until_an_order_takes_their_id()
    {
        const string Reservation = $"/api/v1/inventory/reservations/{FakeGateway.PlacedOrderId}";
        const string Payment = $"/api/v1/payments/{FakeGateway.PlacedOrderId}";
        Read(Reservation).ShouldNotBeNull();
        Read(Payment).ShouldNotBeNull().ShouldContain("Authorised");
        string product = orders.Publish(10.01m);
        orders.Stock(product, 0);

        orders.Place(product).ShouldBe(FakeGateway.PlacedOrderId);
        time.Advance(FakeOrders.Step * 2);

        Read(Reservation).ShouldBeNull("its stock was refused");
        Read(Payment).ShouldNotBeNull().ShouldContain("\"intent\":null");
    }

    [Theory]
    [InlineData(25.50, null, "Authorised")]
    [InlineData(25.01, null, "Declined")]
    [InlineData(25.09, "Pending", "Cancelled")]
    public void A_placed_orders_payment_follows_the_order_and_its_amount(double amount, string? before, string after)
    {
        orders.Stack.ShortWaits = true;
        string product = orders.Publish((decimal)amount);
        orders.Stock(product, 5);
        string path = $"/api/v1/payments/{orders.Place(product)}";
        (Read(path).ShouldNotBeNull().Contains("\"intent\":null", StringComparison.Ordinal)).ShouldBe(before is null);

        time.Advance(FakeOrders.ShortPaymentWait);

        string body = Read(path).ShouldNotBeNull();
        body.ShouldContain($"\"status\":\"{after}\"");
        string expected = ((decimal)amount).ToString(System.Globalization.CultureInfo.InvariantCulture);
        body.ShouldContain($"\"amount\":{expected}");
    }

    [Fact]
    public async Task The_payment_channels_are_told_to_any_signed_in_caller()
    {
        using HttpRequestMessage read = new(HttpMethod.Get, $"{Origin}/api/v1/payments/channels");
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("[]"));
        using HttpResponseMessage response = FakeGateway.Send(read, orders);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldBe("""[{"name":"default","isDefault":true,"onDelivery":false}]""");
    }

    [Fact]
    public void A_read_of_the_payment_channels_with_no_token_is_401() =>
        Send("GET", "/api/v1/payments/channels", token: null).ShouldBe(HttpStatusCode.Unauthorized);

    private HttpStatusCode ReadSaga(string orderId, string? permissions)
    {
        using HttpRequestMessage read = new(HttpMethod.Get, $"{Origin}/api/v1/orders/{orderId}/saga");

        if (permissions is not null)
        {
            read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(permissions));
        }

        using HttpResponseMessage response = FakeGateway.Send(read, orders);

        return response.StatusCode;
    }

    [Fact]
    public void The_sagas_read_wants_the_staff_permission_and_answers_404_for_an_order_with_no_row()
    {
        string id = orders.Place();

        ReadSaga(id, null).ShouldBe(HttpStatusCode.Unauthorized);
        ReadSaga(id, """["orders:write","orders:cancel"]""").ShouldBe(HttpStatusCode.Forbidden);
        ReadSaga(id, """["orders:saga-read"]""").ShouldBe(HttpStatusCode.OK);
        ReadSaga("0199a1b2-0000-7000-8000-0000000000ff", """["orders:saga-read"]""").ShouldBe(HttpStatusCode.NotFound);

        time.Advance(FakeOrders.Step * 3);

        ReadSaga(id, """["orders:saga-read"]""").ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public void A_reservation_read_of_an_order_the_fake_placed_answers_reserved_for_its_product_and_that_order()
    {
        string product = orders.Publish(10.09m);
        orders.Stock(product, 10);
        orders.Place();
        string id = orders.Place(product);

        (HttpStatusCode status, string body) = ReadReservation(id);

        status.ShouldBe(HttpStatusCode.OK);
        body.ShouldContain($"\"orderId\":\"{id}\"");
        body.ShouldContain("\"status\":\"Reserved\"");
        body.ShouldContain($"\"productId\":\"{product}\"");
    }

    [Fact]
    public void A_reservation_read_of_an_order_whose_stock_was_refused_or_that_was_never_placed_is_a_404()
    {
        string product = orders.Publish(19.99m);
        orders.Stock(product, 0);
        orders.Place();
        string refused = orders.Place(product);

        ReadReservation(refused).Status.ShouldBe(HttpStatusCode.NotFound);
        ReadReservation("0199a1b2-0000-7000-8000-0000000000ff").Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("DELETE", "/bff/v1/orders/0199a1b2-0000-7000-8000-000000000002")]
    [InlineData("GET", "/bff/v1/orders/0199a1b2-0000-7000-8000-000000000002/x")]
    [InlineData("GET", "/bff/v1/nothing")]
    [InlineData("GET", "/api/v1/orders/nothing")]
    [InlineData("GET", "/api/v1/catalog/products/mine")]
    [InlineData("GET", "/api/v1/privacy/anything")]
    [InlineData("GET", "/BFF/v1/orders")]
    public void A_request_with_no_token_to_a_guarded_path_the_fake_does_not_serve_is_401(string method, string path) =>
        Send(method, path, token: null).ShouldBe(HttpStatusCode.Unauthorized);

    [Theory]
    [InlineData("DELETE", "/bff/v1/orders/0199a1b2-0000-7000-8000-000000000002")]
    [InlineData("GET", "/bff/v1/orders/0199a1b2-0000-7000-8000-000000000002/x")]
    [InlineData("GET", "/bff/v1/nothing")]
    [InlineData("GET", "/api/v1/orders/nothing")]
    public void The_same_request_with_a_token_is_the_404_of_a_path_with_no_route(string method, string path) =>
        Send(method, path, Jwt("[]")).ShouldBe(HttpStatusCode.NotFound);

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("[]", HttpStatusCode.OK)]
    public void A_request_about_yourself_wants_a_token_and_no_permission(
        string? permissions,
        HttpStatusCode expected) =>
        Send("POST", "/api/v1/privacy/erasure-requests/mine", permissions is null ? null : Jwt(permissions))
            .ShouldBe(expected);

    [Fact]
    public void A_permission_policy_refuses_a_token_without_the_permission_before_the_route_is_matched() =>
        Send("GET", "/api/v1/privacy/anything", Jwt("""["catalog:write"]""")).ShouldBe(HttpStatusCode.Forbidden);

    [Fact]
    public void A_permission_claim_that_is_one_bare_string_is_one_grant_as_the_identity_screen_reads_it()
    {
        Send("POST", "/api/v1/orders", Jwt("\"orders:write\"")).ShouldBe(HttpStatusCode.OK);
        Send("GET", "/api/v1/privacy/anything", Jwt("\"catalog:write\"")).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public void An_anonymous_route_answers_with_no_token() =>
        Send("GET", "/api/v1/catalog/products", token: null).ShouldBe(HttpStatusCode.OK);

    [Fact]
    public void A_path_in_upper_case_reaches_the_arm_it_names()
    {
        string path = $"/BFF/V1/ORDERS/{orders.Place().ToUpperInvariant()}";

        Send("GET", path, Jwt("[]")).ShouldBe(HttpStatusCode.OK);
        Send("POST", "/API/V1/ORDERS", Jwt("""["orders:write"]""")).ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("""{"items":[{"productId":123,"quantity":1}]}""")]
    [InlineData("""{"items":[{"productId":{},"quantity":1}]}""")]
    [InlineData("""{"items":"x"}""")]
    [InlineData("""{"items":[1]}""")]
    [InlineData("""{"items":[]}""")]
    [InlineData("not json")]
    public async Task An_order_body_the_script_cannot_read_still_places_an_unscripted_order(string body)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, Origin + "/api/v1/orders")
        {
            Content = new StringContent(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["orders:write"]"""));

        using HttpResponseMessage response = FakeGateway.Send(request, orders);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldBe($"\"{FakeGateway.PlacedOrderId}\"");
    }

    // The action read is `authenticated` at the edge, so a customer with no permission reaches Payments, which holds
    // no pending action for any fake order and answers the 404 it gives a payment no longer pending, uncached.
    [Theory]
    [InlineData("[]")]
    [InlineData("""["payments:admin"]""")]
    public void A_payment_action_read_reaches_payments_and_is_its_uncached_404(string permissions)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Origin + ActionPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(permissions));

        using HttpResponseMessage response = FakeGateway.Send(request, orders);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    // payments-admin routes GET alone and payments-refund one path, so any other write is the gateway's 404, token or
    // none.
    [Theory]
    [InlineData(null)]
    [InlineData("""["payments:admin"]""")]
    public void A_payment_write_is_the_404_of_a_path_with_no_route(string? permissions) =>
        Send("POST", ActionPath, permissions is null ? null : Jwt(permissions)).ShouldBe(HttpStatusCode.NotFound);

    [Fact]
    public void A_payment_action_read_with_no_token_is_401() =>
        Send("GET", ActionPath, token: null).ShouldBe(HttpStatusCode.Unauthorized);

    [Fact]
    public void A_payment_action_read_of_a_segment_that_is_no_guid_is_the_404_of_a_path_with_no_route() =>
        Send("GET", "/api/v1/payments/nothing/action", Jwt("[]")).ShouldBe(HttpStatusCode.NotFound);

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("[]", HttpStatusCode.Forbidden)]
    public void A_refund_without_payments_admin_is_refused_at_the_edge(string? permissions, HttpStatusCode expected) =>
        Send("POST", RefundPath, permissions is null ? null : Jwt(permissions)).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("""["payments:admin"]""")]
    public void A_refund_of_a_segment_that_is_no_guid_is_the_404_of_a_path_with_no_route(string? permissions) =>
        Send("POST", "/api/v1/payments/nothing/refunds", permissions is null ? null : Jwt(permissions))
            .ShouldBe(HttpStatusCode.NotFound);

    // No fake payment is captured, so Payments refuses every refund its validator passes by its rule.
    [Theory]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"goods_returned"}""")]
    [InlineData($$"""{"REFUNDID":"{{RefundGuid}}","amount":"12.50","currency":"EUR","reason":"goods returned"}""")]
    [InlineData($$"""{{{RefundId}},"amount":12,"currency":"JPY","reason":"x"}""")]
    [InlineData($$"""{{{RefundId}},"amount":1.125,"currency":"KWD","reason":"x"}""")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","lines":null}""")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","lines":[{{Line}}]}""")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","sequence":1}""")]
    public async Task A_refund_the_validator_passes_is_refused_as_nothing_is_captured(string body)
    {
        (HttpStatusCode status, JsonElement problem) = await Refund(body);

        status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().ShouldBe("payment.refund.nothing_captured");
    }

    // The members are those Payments' own route named when it was sent each body.
    [Theory]
    [InlineData("{}", "RefundId,Currency,Reason")]
    [InlineData("""{"amount":12.50,"currency":"EUR","reason":"x"}""", "RefundId")]
    [InlineData(
        """{"refundId":"00000000-0000-0000-0000-000000000000","amount":12.50,"currency":"EUR","reason":"x"}""",
        "RefundId")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","sequence":-1}""", "Sequence")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"eur","reason":"x"}""", "Currency")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EURO","reason":"x"}""", "Currency")]
    [InlineData($$"""{{{RefundId}},"amount":0,"currency":"EUR","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"amount":-1,"currency":"EUR","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"currency":"EUR","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"amount":12.505,"currency":"EUR","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"JPY","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"amount":1e15,"currency":"EUR","reason":"x"}""", "Amount")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":" "}""", "Reason")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":null}""", "Reason")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"a\nb"}""", "Reason")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"a\u0378b"}""", "Reason")]
    [InlineData($$"""{{{RefundId}},"amount":0,"currency":"eur","reason":""}""", "Currency,Reason")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","lines":[null]}""", "Lines")]
    [InlineData(
        $$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"x","lines":[{{Line}},{{Line}}]}""",
        "Lines")]
    [InlineData($$"""{{{RefundId}},"amount":12.49,"currency":"EUR","reason":"x","lines":[{{Line}}]}""", "Lines")]
    public async Task A_refund_the_validator_refuses_is_a_400_naming_each_member(string body, string members)
    {
        (HttpStatusCode status, JsonElement problem) = await Refund(body);

        status.ShouldBe(HttpStatusCode.BadRequest);
        problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ShouldBe(members.Split(','));
    }

    [Fact]
    public async Task A_refund_of_the_empty_order_id_is_a_400_naming_it()
    {
        (HttpStatusCode status, JsonElement problem) = await Refund("{}", $"/api/v1/payments/{Guid.Empty}/refunds");

        status.ShouldBe(HttpStatusCode.BadRequest);
        problem.GetProperty("errors").EnumerateObject().Select(e => e.Name)
            .ShouldBe(["OrderId", "RefundId", "Currency", "Reason"]);
    }

    [Theory]
    [InlineData(FakeRefunds.MaxReasonLength, HttpStatusCode.UnprocessableEntity)]
    [InlineData(FakeRefunds.MaxReasonLength + 1, HttpStatusCode.BadRequest)]
    public async Task A_refund_reason_is_bounded_where_payments_bounds_it(int length, HttpStatusCode expected)
    {
        string reason = new('x', length);

        (HttpStatusCode status, _) = await Refund(
            $$"""{{{RefundId}},"amount":12.50,"currency":"EUR","reason":"{{reason}}"}""");

        status.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("""{"refundId":"nope","amount":12.50,"currency":"EUR","reason":"x"}""")]
    [InlineData($$"""{{{RefundId}},"amount":"abc","currency":"EUR","reason":"x"}""")]
    [InlineData($$"""{{{RefundId}},"amount":1e30,"currency":"EUR","reason":"x"}""")]
    [InlineData($$"""{{{RefundId}},"amount":12.50,"currency":5,"reason":"x"}""")]
    public async Task A_refund_body_the_endpoint_cannot_read_is_a_400_before_the_validator(string body)
    {
        (HttpStatusCode status, JsonElement problem) = await Refund(body);

        status.ShouldBe(HttpStatusCode.BadRequest);
        problem.GetProperty("code").GetString().ShouldBe("request.unreadable");
    }

    private async Task<(HttpStatusCode Status, JsonElement Problem)> Refund(string body, string path = RefundPath)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, Origin + path)
        {
            Content = new StringContent(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["payments:admin"]"""));

        using HttpResponseMessage response = FakeGateway.Send(request, orders);
        using JsonDocument problem = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        return (response.StatusCode, problem.RootElement.Clone());
    }

    private static string Jwt(string permissions) => TokenServiceTests.Jwt($$"""{"permission":{{permissions}}}""");

    private HttpStatusCode Send(string method, string path, string? token)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), Origin + path);

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = FakeGateway.Send(request, orders);

        return response.StatusCode;
    }
}
