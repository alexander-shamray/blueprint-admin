using System.Net;
using System.Net.Http.Headers;
using Admin.Host.Fakes;
using Admin.Host.Tests.Identity;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Fakes;

/// <summary>
/// Exchange behind the fake gateway: the route's permission, then what the live service answered with no ERP named.
/// </summary>
public sealed class FakeExchangeTests
{
    private const string FlowRule = "must be one of: products, prices, stock";
    private const string Document = "/documents/0199b0c4-2f6e-7c11-8a4d-6e1f3a5b7c9d";

    private readonly FakeOrders orders = new(
        new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void The_routes_want_a_token_and_then_the_exchange_permission()
    {
        Send("GET", "/status", null, null).Status.ShouldBe(HttpStatusCode.Unauthorized);
        Send("GET", "/status", null, """["orders:list"]""").Status.ShouldBe(HttpStatusCode.Forbidden);
        Send("GET", "/status").Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("GET", "/status", null, HttpStatusCode.OK, "\"on\":false")]
    [InlineData("GET", "/refusals", null, HttpStatusCode.OK, "\"items\":[]")]
    [InlineData("GET", "/refusals?limit=5&flow=stock", null, HttpStatusCode.OK, "\"items\":[]")]
    [InlineData("GET", "/refusals?flow=nope", null, HttpStatusCode.BadRequest, FlowRule)]
    [InlineData("GET", "/documents", null, HttpStatusCode.OK, "\"items\":[]")]
    [InlineData("POST", "/full", """{"flow":"stock"}""", HttpStatusCode.UnprocessableEntity, "exchange.off")]
    [InlineData("POST", "/full", "{}", HttpStatusCode.UnprocessableEntity, "exchange.off")]
    [InlineData("POST", "/full", """{"flow":"nope"}""", HttpStatusCode.BadRequest, FlowRule)]
    [InlineData("POST", "/full", null, HttpStatusCode.BadRequest, "request.unreadable")]
    [InlineData("POST", Document + "/resend", null, HttpStatusCode.NotFound, "exchange.document_not_found")]
    [InlineData("POST", Document + "/close", null, HttpStatusCode.NotFound, "exchange.document_not_found")]
    public void Each_operation_answers_as_the_service_did_with_no_erp(
        string method,
        string path,
        string? body,
        HttpStatusCode status,
        string holds)
    {
        (HttpStatusCode answered, string text) = Send(method, path, body);

        answered.ShouldBe(status);
        text.ShouldContain(holds);
    }

    [Theory]
    [InlineData("POST", "/documents/nope/close")]
    [InlineData("GET", "/nothing")]
    public void A_path_the_service_maps_no_route_for_is_the_bare_404(string method, string path)
    {
        (HttpStatusCode status, string body) = Send(method, path);

        status.ShouldBe(HttpStatusCode.NotFound);
        body.ShouldNotContain("exchange.document_not_found");
    }

    private (HttpStatusCode Status, string Body) Send(
        string method,
        string path,
        string? body = null,
        string? permissions = """["exchange:admin"]""")
    {
        using HttpRequestMessage request = new(new HttpMethod(method), "http://gateway.test/api/v1/exchange" + path)
        {
            Content = body is null ? null : new StringContent(body),
        };

        if (permissions is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                TokenServiceTests.Jwt($$"""{"permission":{{permissions}}}"""));
        }

        using HttpResponseMessage response = FakeGateway.Send(request, orders);

        string text = response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();

        return (response.StatusCode, text);
    }
}
