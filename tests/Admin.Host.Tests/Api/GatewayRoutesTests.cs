using Admin.Host.Api;
using Shouldly;

namespace Admin.Host.Tests.Api;

public sealed class GatewayRoutesTests
{
    [Theory]
    [InlineData("GET", "/api/v1/catalog/products/", "anonymous")]
    [InlineData("GET", "/api/v1/catalog/products", "anonymous")]
    [InlineData("POST", "/api/v1/catalog/products/", "authenticated")]
    [InlineData("PUT", "/api/v1/catalog/products/", "authenticated")]
    [InlineData("DELETE", "/api/v1/catalog/products/", GatewayRoutes.NoRoute)]
    [InlineData("GET", "/api/v1/catalog/products/mine", "authenticated")]
    [InlineData("GET", "/api/v1/catalog/products/mine/", "authenticated")]
    [InlineData("GET", "/api/v1/catalog/products/mine/orders", "authenticated")]
    [InlineData("POST", "/api/v1/catalog/products/mine", "authenticated")]
    [InlineData("DELETE", "/api/v1/privacy/subjects/1", "privacy:erase")]
    [InlineData("POST", "/api/v1/privacy/erasure-requests/mine", "authenticated")]
    [InlineData("GET", "/api/v1/privacy/erasure-requests/mine", "privacy:erase")]
    [InlineData("POST", "/api/v1/orders/", "authenticated")]
    [InlineData("DELETE", "/api/v1/orders/{id}/cancel", "authenticated")]
    [InlineData("GET", "/api/v1/inventory/items", "inventory:admin")]
    [InlineData("GET", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/action", "authenticated")]
    [InlineData("GET", "/api/v1/payments/{id}/action/", "authenticated")]
    [InlineData("POST", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/action", GatewayRoutes.NoRoute)]
    [InlineData("DELETE", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001", GatewayRoutes.NoRoute)]
    [InlineData("GET", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001", "payments:admin")]
    [InlineData("GET", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/action/more", "payments:admin")]
    [InlineData("GET", "/api/v1/payments//action", "payments:admin")]
    [InlineData("GET", "/api/v1/payments/channels", "authenticated")]
    [InlineData("GET", "/api/v1/payments/channels/", "authenticated")]
    [InlineData("GET", "/api/v1/payments/channels/more", "payments:admin")]
    [InlineData("POST", "/api/v1/payments/channels", GatewayRoutes.NoRoute)]
    [InlineData("POST", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/refunds", "payments:admin")]
    [InlineData("POST", "/api/v1/payments/{orderId}/refunds", "payments:admin")]
    [InlineData("POST", "/api/v1/payments/nothing/refunds", GatewayRoutes.NoRoute)]
    [InlineData("POST", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/refunds/more", GatewayRoutes.NoRoute)]
    [InlineData("PUT", "/api/v1/payments/7f1c0000-0000-0000-0000-000000000001/refunds", GatewayRoutes.NoRoute)]
    [InlineData("DELETE", "/api/v1/cart/lines/1", "authenticated")]
    [InlineData("GET", "/api/v1/visitor-cart", "anonymous")]
    [InlineData("POST", "/api/v1/visitor-cart", "anonymous")]
    [InlineData("POST", "/api/v1/visitor-cart/lines", GatewayRoutes.NoRoute)]
    [InlineData("POST", "/bff/v1/checkout/quote", "authenticated")]
    [InlineData("GET", "/api/v1/unknown", GatewayRoutes.NoRoute)]
    [InlineData("GET", "/api/v1/catalogue", GatewayRoutes.NoRoute)]
    public void Each_method_and_path_gets_the_policy_of_the_route_that_matches(
        string method,
        string path,
        string policy)
    {
        GatewayRoutes.PolicyFor(method, path, GatewayRoutes.Routes).ShouldBe(policy);
    }

    [Theory]
    [InlineData("/api/v1/catalog/{**catch-all}", "/api/v1/catalog/")]
    [InlineData("/bff/v1/{**catch-all}", "/bff/v1/")]
    [InlineData("/api/v1/catalog/products/mine/{**catch-all}", "/api/v1/catalog/products/mine/")]
    [InlineData("/api/v1/payments/{orderId}/action", "/api/v1/payments/{orderId}/action")]
    [InlineData("/api/v1/payments/{orderId:guid}/refunds", "/api/v1/payments/{orderId:guid}/refunds")]
    public void A_route_path_is_cut_at_its_catch_all_or_kept_whole_when_it_has_none(string routePath, string prefix)
    {
        GatewayRoutes.PrefixOf(routePath).ShouldBe(prefix);
    }
}
