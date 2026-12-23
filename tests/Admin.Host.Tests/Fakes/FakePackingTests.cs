using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Admin.Host.Fakes;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Fakes;

/// <summary>The packing calls the Scenario makes, on a stack that packs an order as it is confirmed.</summary>
public sealed class FakePackingTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeOrders orders;

    public FakePackingTests() => orders = new FakeOrders(time);

    [Fact]
    public async Task A_confirmed_order_is_already_packed_so_its_claim_is_refused_and_its_packing_changes_nothing()
    {
        string id = orders.Place();
        time.Advance(FakeOrders.Step);
        string? before = orders.Detail(id);

        (await Send(id, "claim")).ShouldBe((HttpStatusCode.UnprocessableEntity, "order.not_claimable"));
        (await Send(id, "packed")).ShouldBe((HttpStatusCode.NoContent, null));
        orders.Detail(id).ShouldBe(before);
    }

    [Fact]
    public async Task An_order_not_confirmed_yet_and_one_cancelled_cannot_be_packed()
    {
        string id = orders.Place();
        (await Send(id, "packed")).ShouldBe((HttpStatusCode.UnprocessableEntity, "order.not_packable"));

        orders.Cancel(id);
        time.Advance(FakeOrders.Step * 3);
        (await Send(id, "packed")).ShouldBe((HttpStatusCode.UnprocessableEntity, "order.not_packable"));
    }

    [Theory]
    [InlineData("claim")]
    [InlineData("packed")]
    public async Task An_order_never_placed_is_a_404_and_a_caller_without_the_permission_a_403(string action)
    {
        (await Send(Guid.Empty.ToString("D"), action)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await Send(orders.Place(), action, "orders:write")).Status.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task<(HttpStatusCode Status, string? Code)> Send(
        string id,
        string action,
        string permission = "orders:fulfil")
    {
        string claims = Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"permission":["{{permission}}"]}"""));
        string url = $"http://localhost:5000/api/v1/packing/orders/{id}/{action}";
        using HttpRequestMessage request = new(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", $"h.{claims}.s");
        using HttpResponseMessage response = FakeGateway.Send(request, orders);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return (response.StatusCode, body.Length == 0 ? null : JsonNode.Parse(body)?["code"]?.GetValue<string>());
    }
}
