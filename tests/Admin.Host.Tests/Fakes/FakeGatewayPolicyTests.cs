using System.Net;
using System.Net.Http.Headers;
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

    // #268: every recorded problem body is typed as the platform types it, not as plain JSON.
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

        return (response.StatusCode, response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult());
    }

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

    // No fake payment is captured, so Payments refuses every well-formed refund by its rule, and one with no id by its
    // validator.
    [Theory]
    [InlineData(
        """{"refundId":"0199b0c4-2f6e-7c11-8a4d-6e1f3a5b7c9d","amount":12.50,"currency":"EUR","reason":"returned"}""",
        HttpStatusCode.UnprocessableEntity,
        "payment.refund.nothing_captured")]
    [InlineData("{}", HttpStatusCode.BadRequest, "RefundId")]
    public async Task A_refund_reaches_payments_which_refuses_it(string body, HttpStatusCode expected, string named)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, Origin + RefundPath)
        {
            Content = new StringContent(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("""["payments:admin"]"""));

        using HttpResponseMessage response = FakeGateway.Send(request, orders);

        response.StatusCode.ShouldBe(expected);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(named);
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
