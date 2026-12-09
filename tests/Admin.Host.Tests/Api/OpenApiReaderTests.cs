using System.Text.Json;
using Admin.Host.Api;
using Admin.Host.Config;
using Shouldly;

namespace Admin.Host.Tests.Api;

public sealed class OpenApiReaderTests
{
    internal static JsonDocument Fixture(string name)
    {
        using Stream stream = typeof(AdminOptions).Assembly.GetManifestResourceStream(name)!;

        return JsonDocument.Parse(stream);
    }

    private static IReadOnlyList<ApiOperation> Read(string source, string fixture, string gateway = "http://localhost:5000")
    {
        using JsonDocument document = Fixture(fixture);

        return OpenApiReader.Read(source, document.RootElement, gateway);
    }

    [Fact]
    public void Catalog_operations_are_rebased_onto_the_gateway_with_their_edge_policy()
    {
        IReadOnlyList<ApiOperation> operations = Read("catalog", "openapi-catalog.json");

        operations.Select(o => (o.Id, o.Method, o.Url, o.EdgePolicy)).ShouldBe(
        [
            ("catalog:PublishProduct", "POST", "http://localhost:5000/api/v1/catalog/products", "authenticated"),
            ("catalog:GetProducts", "GET", "http://localhost:5000/api/v1/catalog/products", "anonymous"),
            ("catalog:ChangePrice", "PUT", "http://localhost:5000/api/v1/catalog/products/{id}/price", "authenticated"),
            ("catalog:WithdrawProduct", "POST", "http://localhost:5000/api/v1/catalog/products/{id}/withdrawal", "authenticated"),
            ("catalog:GetOwnProducts", "GET", "http://localhost:5000/api/v1/catalog/products/mine", "authenticated"),
            ("catalog:GetProduct", "GET", "http://localhost:5000/api/v1/catalog/products/{id}", "anonymous"),
        ]);
        operations.ShouldAllBe(o => o.Source == "catalog" && o.Available);
    }

    [Fact]
    public void Query_and_path_parameters_are_listed_with_their_type()
    {
        ApiOperation list = Read("catalog", "openapi-catalog.json").Single(o => o.Name == "GetProducts");
        list.QueryParameters.ShouldBe(
        [
            new ApiParameter("cursor", false, "string"),
            new ApiParameter("q", false, "string"),
            new ApiParameter("sort", false, "string"),
            new ApiParameter("limit", false, "integer"),
        ]);
        list.PathParameters.ShouldBeEmpty();
        list.ExampleBody.ShouldBeNull();
        list.HasCommandId.ShouldBeFalse();

        ApiOperation cancel = Read("ordering", "openapi-ordering.json").Single(o => o.Name == "CancelOrder");
        cancel.Url.ShouldBe("http://localhost:5000/api/v1/orders/{id}/cancel");
        cancel.PathParameters.ShouldBe([new ApiParameter("id", true, "string")]);
    }

    [Fact]
    public void A_service_the_gateway_does_not_front_is_sent_to_at_its_own_url_with_no_gateway_policy()
    {
        using JsonDocument document =
            JsonDocument.Parse("""{"paths":{"/v1/orders/{id}":{"get":{"operationId":"GetPoints"}}}}""");

        ApiOperation get = OpenApiReader
            .Read("loyalty", document.RootElement, "http://localhost:5000", "http://localhost:5110/")
            .ShouldHaveSingleItem();

        get.Url.ShouldBe("http://localhost:5110/v1/orders/{id}");
        get.EdgePolicy.ShouldBe(GatewayRoutes.Direct);
    }

    [Fact]
    public void An_operation_parameter_overrides_the_path_level_one_with_the_same_name_and_location()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {"paths":{"/v1/orders/{id}":{
              "parameters":[{"name":"id","in":"path","schema":{"type":"string"}},{"name":"id","in":"query","schema":{"type":"string"}},{"name":"trace","in":"query"}],
              "get":{"operationId":"GetOrder","parameters":[{"name":"id","in":"path","required":true,"schema":{"type":"integer"}}]}}}}
            """);

        ApiOperation get = OpenApiReader.Read("ordering", document.RootElement, "http://localhost:5000").ShouldHaveSingleItem();

        get.PathParameters.ShouldBe([new ApiParameter("id", true, "integer")]);
        get.QueryParameters.Select(p => p.Name).ShouldBe(["id", "trace"]);
    }

    [Fact]
    public void Run_locally_bodies_replace_the_synthesized_example_where_one_exists()
    {
        ApiOperation publish = Read("catalog", "openapi-catalog.json").Single(o => o.Name == "PublishProduct");

        JsonDocument.Parse(publish.ExampleBody!).RootElement.GetProperty("name").GetString().ShouldBe("Walnut desk");
        publish.HasCommandId.ShouldBeTrue();

        ApiOperation cancel = Read("ordering", "openapi-ordering.json").Single(o => o.Name == "CancelOrder");
        JsonDocument.Parse(cancel.ExampleBody!).RootElement.GetProperty("reason").GetString().ShouldBe("customer_request");
        cancel.HasCommandId.ShouldBeFalse();
    }

    // The recorded documents carry the media type's example where the backend declares one (WithRequestExample).
    [Fact]
    public void An_operation_without_a_run_locally_body_takes_the_documents_own_example()
    {
        ApiOperation price = Read("catalog", "openapi-catalog.json").Single(o => o.Name == "ChangePrice");
        JsonElement body = JsonDocument.Parse(price.ExampleBody!).RootElement;
        body.GetProperty("amount").GetDecimal().ShouldBe(54.9m);
        body.GetProperty("currency").GetString().ShouldBe("EUR");
        price.HasCommandId.ShouldBeTrue();

        ApiOperation erasure = Read("privacy", "openapi-privacy.json").Single(o => o.Name == "RaiseErasureRequest");
        JsonDocument.Parse(erasure.ExampleBody!).RootElement.GetProperty("subjectId").GetString().ShouldBe("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d");
        erasure.HasCommandId.ShouldBeFalse();
    }

    [Fact]
    public void A_media_types_example_wins_over_the_placeholder_its_schema_would_give()
    {
        const string Document = """
        { "paths": { "/v1/things/": { "put": { "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": { "count": { "type": "integer" } } }, "example": { "count": 7 } } } } } } } }
        """;
        using JsonDocument document = JsonDocument.Parse(Document);

        ApiOperation put = OpenApiReader.Read("catalog", document.RootElement, "http://localhost:5000").ShouldHaveSingleItem();

        JsonDocument.Parse(put.ExampleBody!).RootElement.GetProperty("count").GetInt32().ShouldBe(7);
    }

    [Fact]
    public void An_operation_without_a_run_locally_body_gets_a_synthesized_example()
    {
        const string Document = """
        { "paths": { "/v1/things/": { "put": { "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": { "commandId": { "type": "string", "format": "uuid" }, "count": { "type": ["integer","string"] } } } } } } } } } }
        """;
        using JsonDocument document = JsonDocument.Parse(Document);

        ApiOperation put = OpenApiReader.Read("catalog", document.RootElement, "http://localhost:5000/").ShouldHaveSingleItem();

        put.Name.ShouldBe("PUT /v1/things/");
        put.Id.ShouldBe("catalog:PUT /v1/things/");
        put.Url.ShouldBe("http://localhost:5000/api/v1/things/");
        put.EdgePolicy.ShouldBe(GatewayRoutes.NoRoute);
        JsonDocument.Parse(put.ExampleBody!).RootElement.GetProperty("count").GetInt32().ShouldBe(0);
        put.HasCommandId.ShouldBeTrue();
    }

    [Fact]
    public void A_document_without_paths_has_no_operations()
    {
        using JsonDocument document = JsonDocument.Parse("""{"openapi":"3.1.1"}""");

        OpenApiReader.Read("catalog", document.RootElement, "http://localhost:5000").ShouldBeEmpty();
    }

    [Fact]
    public void Curated_operations_are_the_bff_quote_and_order_reads_and_every_hosts_readiness()
    {
        IReadOnlyList<ApiOperation> curated = CuratedOperations.All(new AdminOptions());

        curated.Select(o => (o.Id, o.Method, o.Url, o.EdgePolicy)).ShouldBe(
        [
            ("bff:Quote", "POST", "http://localhost:5000/bff/v1/checkout/quote", "authenticated"),
            ("bff:ListOrders", "GET", "http://localhost:5000/bff/v1/orders", "authenticated"),
            ("bff:GetOrder", "GET", "http://localhost:5000/bff/v1/orders/{id}", "authenticated"),
            ("bff:IssueProductImageUpload", "POST", "http://localhost:5000/bff/v1/product-images", "authenticated"),
            ("bff:GetSavedAddress", "GET", "http://localhost:5000/bff/v1/saved-address", "authenticated"),
            ("bff:PutSavedAddress", "PUT", "http://localhost:5000/bff/v1/saved-address", "authenticated"),
            ("edge:GetProductImage", "GET", "http://127.0.0.1:9000/products/{seller}/{file}", GatewayRoutes.Direct),
            ("health:gateway", "GET", "http://localhost:5000/health/ready", GatewayRoutes.Direct),
            ("health:catalog", "GET", "http://localhost:5102/health/ready", GatewayRoutes.Direct),
            ("health:ordering", "GET", "http://localhost:5101/health/ready", GatewayRoutes.Direct),
            ("health:bff", "GET", "http://localhost:5200/health/ready", GatewayRoutes.Direct),
            ("health:inventory", "GET", "http://localhost:5103/health/ready", GatewayRoutes.Direct),
            ("health:payments", "GET", "http://localhost:5104/health/ready", GatewayRoutes.Direct),
            ("health:privacy", "GET", "http://localhost:5105/health/ready", GatewayRoutes.Direct),
            ("simulator:Requests", "GET", "http://localhost:5190/__admin/requests", GatewayRoutes.Direct),
            ("carrier:Requests", "GET", "http://localhost:5191/__admin/requests", GatewayRoutes.Direct),
            ("carrier:FindBookings", "POST", "http://localhost:5191/__admin/requests/find", GatewayRoutes.Direct),
            ("carrier:FindFeedPolls", "POST", "http://localhost:5191/__admin/requests/find", GatewayRoutes.Direct),
        ]);
        JsonDocument.Parse(curated[0].ExampleBody!).RootElement.GetProperty("currency").GetString().ShouldBe("EUR");
    }

    [Fact]
    public void The_carrier_feed_filter_asks_for_the_order_whose_id_its_body_names()
    {
        ApiOperation feed = CuratedOperations.All(new AdminOptions()).Single(o => o.Id == "carrier:FindFeedPolls");

        feed.PathParameters.ShouldBe([new ApiParameter("orderId", true, "string")]);
        feed.ExampleBody.ShouldNotBeNull().ShouldContain("{orderId}");
    }
}
