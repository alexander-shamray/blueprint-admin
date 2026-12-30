using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Host.Api;
using Admin.Host.Config;
using Admin.Host.Identity;

namespace Admin.Host.Fakes;

/// <summary>
/// The gateway and the services behind it in FakePlatform mode, for the calls run-locally.md makes.
/// Authorization follows the real layering: the gateway's route policy (401 with no token), then
/// the service's permission (403 without it). Bodies are shaped like the platform's DTOs.
/// </summary>
internal static partial class FakeGateway
{
    public const string PublishedProductId = "0199a1b2-0000-7000-8000-000000000001";
    public const string PlacedOrderId = "0199a1b2-0000-7000-8000-000000000002";

    private const string Products = """
        {"items":[{"productId":"0199a1b2-0000-7000-8000-00000000000a","name":"Walnut desk","thumbnailUrl":null,"amount":19.99,"currency":"EUR","publishedAt":"2026-09-15T08:00:00+00:00"},{"productId":"0199a1b2-0000-7000-8000-00000000000b","name":"Oak shelf","thumbnailUrl":null,"amount":49.5,"currency":"EUR","publishedAt":"2026-09-15T08:01:00+00:00"}],"nextCursor":null}
        """;

    private const string Quote = """
        {"currency":"EUR","lines":[{"productId":"0199a1b2-0000-7000-8000-00000000000a","name":"Walnut desk","amount":19.99,"quantity":1,"lineTotal":19.99}],"total":19.99,"unpriced":[]}
        """;

    /// <summary>
    /// The listing's first product, stocked: StockDto's shape as Inventory answered GET stock on 2026-10-03
    /// after a PUT of onHand 10.
    /// </summary>
    private const string Stock = $$"""
        {"productId":"{{StockedProductId}}","available":10,"reserved":0,"updatedAt":"2026-10-03T16:32:05.7380524+00:00"}
        """;

    /// <summary>
    /// The placed order's reservation and payment, recorded from the live services on 2026-10-03 after the saga ran
    /// an order through, with the fake's ids in place of the recorded ones; the amount is a SQL decimal, so it keeps
    /// four places, and the reference is <c>psp_</c> plus blueprint-backend's <c>StartRequest.IdempotencyKey</c>.
    /// </summary>
    private const string Reservation = $$"""
        {"orderId":"{{PlacedOrderId}}","status":"Reserved","lines":[{"productId":"{{StockedProductId}}","quantity":1}],"updatedAt":"2026-10-03T18:07:47.4619358+00:00"}
        """;

    private const string Payment = $$"""
        {"orderId":"{{PlacedOrderId}}","order":{"placedAt":"2026-10-03T18:07:45.8122024+00:00","cancelledAt":null},
        "intent":{"status":"Authorised","reference":"psp_start:{{PlacedOrderId}}","amount":19.9900,"currency":"EUR",
        "declineReason":null,"createdAt":"2026-10-03T18:07:48.8202263+00:00"},"refund":null}
        """;

    /// <summary>
    /// The one channel blueprint-backend's <c>deploy/compose/services/payments.yml</c> configures, as its
    /// <c>PaymentChannelView</c> tells it.
    /// </summary>
    private const string PaymentChannels = """[{"name":"default","isDefault":true,"onDelivery":false}]""";

    internal const string StockedProductId = "0199a1b2-0000-7000-8000-00000000000a";

    /// <summary>
    /// The BFF's answer to an order it holds no row for, as blueprint-backend <c>OrderReadErrors.NotFound</c> words it
    /// and <c>tests/Web.Bff.Tests/OrderEndpointTests.cs</c> reads it: status, code and detail.
    /// </summary>
    private const string OrderNotFound = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"code":"order.not_found","detail":"No order with that id."}
        """;

    /// <summary>
    /// Catalog's rule errors as <c>ToHttpResult</c> writes them: <c>ErrorType.Rule</c> is a 422 with the error's code
    /// and description (blueprint-backend <c>ResultExtensions</c>, <c>ProductErrors</c>).
    /// </summary>
    internal static HttpResponseMessage Rule(string code, string detail) =>
        FakeHttp.RecordedProblem(
            HttpStatusCode.UnprocessableEntity,
            JsonSerializer.Serialize(new
            {
                type = "https://tools.ietf.org/html/rfc4918#section-11.2",
                title = "Unprocessable Entity",
                status = 422,
                code,
                detail,
            }));

    /// <summary>The content types the BFF signs an upload for, and the extension each key carries (<c>ProductImageKeys</c>).</summary>
    private static readonly Dictionary<string, string> ImageExtensions = new(StringComparer.Ordinal)
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
    };

    private const long MaxImageBytes = 5 * 1024 * 1024;

    [GeneratedRegex("^uploads/(?<seller>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\.(png|jpg|webp)$")]
    private static partial Regex UploadKeyShape();

    [GeneratedRegex("^/api/v1/catalog/products/(?<id>[0-9a-fA-F-]{36})$")]
    private static partial Regex ProductReadPath();

    [GeneratedRegex("^/api/v1/orders/(?<id>[0-9a-fA-F-]{36})/cancel$")]
    private static partial Regex CancelPath();

    [GeneratedRegex("^/api/v1/packing/orders/(?<id>[0-9a-fA-F-]{36})/(?<action>claim|packed)$")]
    private static partial Regex PackingPath();

    [GeneratedRegex("^/api/v1/orders/(?<id>[0-9a-fA-F-]{36})/saga$")]
    private static partial Regex SagaPath();

    // The BFF maps `/{id:guid}`, which takes any form Guid.TryParse reads; a segment that is not one matches no route.
    [GeneratedRegex("^/bff/v1/orders/(?<id>[^/]+)$")]
    private static partial Regex OrderReadPath();

    [GeneratedRegex("^/api/v1/inventory/stock/(?<id>[0-9a-fA-F-]{36})$")]
    private static partial Regex StockPath();

    [GeneratedRegex("^/api/v1/inventory/reservations/(?<id>[0-9a-fA-F-]{36})(?<action>/release|/reinstate)?$")]
    private static partial Regex ReservationPath();

    [GeneratedRegex("^/api/v1/payments/(?<id>[0-9a-fA-F-]{36})$")]
    private static partial Regex PaymentPath();

    // Payments maps `/{orderId:guid}/action`, so the segment is read as OrderReadPath's is.
    [GeneratedRegex("^/api/v1/payments/(?<id>[^/]+)/action$")]
    private static partial Regex PaymentActionPath();

    [GeneratedRegex("^/api/v1/payments/(?<id>[^/]+)/refunds$")]
    private static partial Regex PaymentRefundPath();

    [GeneratedRegex("^/api/v1/privacy/erasure-requests(?:/(?<id>[0-9a-fA-F-]{36})(?<action>/reissue)?)?$")]
    private static partial Regex ErasurePath();

    private const string ErasureNotFound = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"code":"erasure_request.not_found","detail":"No erasure request under that identifier."}
        """;

    public static HttpResponseMessage Send(HttpRequestMessage request, FakeOrders orders, AdminOptions? options = null)
    {
        options ??= new AdminOptions();
        // YARP and ASP.NET routing ignore case; every id is read as a Guid, so lower case is its canonical form.
        string path = request.RequestUri!.AbsolutePath.TrimEnd('/').ToLowerInvariant();
        string[]? permissions = Permissions(request);
        Match orderRead = OrderReadPath().Match(path);
        Match productRead = ProductReadPath().Match(path);

        // The platform's routes alone: this gateway answers only the platform's recorded paths (adopter manifest §8).
        string policy = StackServices.Platform.PolicyFor(request.Method.Method, path);
        HttpResponseMessage response = EdgePolicy(policy, permissions) ?? (request.Method.Method, path) switch
        {
            ("GET", "/api/v1/catalog/products") => FakeHttp.Json(HttpStatusCode.OK, Products),
            ("GET", _) when productRead.Success => ProductSummary(orders, productRead.Groups["id"].Value) is { } summary
                ? FakeHttp.Json(HttpStatusCode.OK, summary)
                : FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found"),
            ("POST", "/api/v1/catalog/products") => Authorize(
                permissions,
                "catalog:write",
                () => Published(orders, request, options.ImageEdgeUrl)),
            ("POST", "/bff/v1/product-images") => Authorize(
                permissions,
                "catalog:write",
                () => ImageUpload(orders, request, options.ObjectStoreUrl)),
            ("GET", "/bff/v1/saved-address") => Authorize(
                permissions,
                null,
                () => orders.Address(Seller(request)) is { } saved
                    ? FakeHttp.Json(HttpStatusCode.OK, saved)
                    : FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found")),
            ("PUT", "/bff/v1/saved-address") => Authorize(permissions, null, () => SavedAddress(orders, request)),
            ("POST", "/api/v1/orders") => Authorize(permissions, "orders:write", () => Placed(orders, request)),
            ("POST", var p) when CancelPath().Match(p) is { Success: true } cancel => Authorize(
                permissions,
                "orders:cancel",
                () => Cancelled(orders, cancel.Groups["id"].Value)),
            ("POST", var p) when PackingPath().Match(p) is { Success: true } packing =>
                Authorize(permissions, "orders:fulfil", () => Packing(orders, packing)),
            ("GET", var p) when SagaPath().Match(p) is { Success: true } saga => Authorize(
                permissions,
                "orders:saga-read",
                () => orders.Saga(saga.Groups["id"].Value) is { } state
                    ? FakeHttp.Json(HttpStatusCode.OK, state)
                    : FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found")),
            ("POST", "/bff/v1/checkout/quote") => Authorize(
                permissions,
                null,
                () => FakeHttp.Json(HttpStatusCode.OK, Quote)),
            ("GET", "/bff/v1/orders") => Authorize(
                permissions,
                null,
                () => FakeHttp.Json(HttpStatusCode.OK, orders.Page())),
            ("GET", _) when orderRead.Success => Authorize(
                permissions,
                null,
                () => OrderRead(orders, orderRead.Groups["id"].Value)),
            (_, var p) when p.StartsWith("/api/v1/inventory/", StringComparison.Ordinal) => Authorize(
                permissions,
                "inventory:admin",
                () => Inventory(orders, request, p)),
            ("GET", "/api/v1/payments/channels") => Authorize(
                permissions,
                null,
                () => FakeHttp.Json(HttpStatusCode.OK, PaymentChannels)),
            ("GET", var p) when PaymentActionPath().Match(p) is { Success: true } action =>
                Authorize(permissions, null, () => PaymentAction(action.Groups["id"].Value)),
            ("POST", var p) when PaymentRefundPath().Match(p) is { Success: true } refund
                && Guid.TryParse(Uri.UnescapeDataString(refund.Groups["id"].Value), out Guid refunded) =>
                Authorize(permissions, "payments:admin", () => FakeRefunds.Answer(refunded, request)),
            ("GET", var p) when p.StartsWith("/api/v1/payments/", StringComparison.Ordinal) =>
                Authorize(permissions, "payments:admin", () => Payments(orders, p)),
            // A caller's request about themselves (ADR-374): the subject is the token's, and no permission is asked.
            ("POST", "/api/v1/privacy/erasure-requests/mine") => Authorize(
                permissions,
                null,
                () => FakeHttp.Json(HttpStatusCode.OK, $"\"{orders.Erasures.Raise(Guid.Parse(Seller(request)))}\"")),
            (_, var p) when p.StartsWith("/api/v1/privacy/", StringComparison.Ordinal) => Authorize(
                permissions,
                "privacy:erase",
                () => Privacy(orders.Erasures, request, p)),
            (_, var p) when p.StartsWith("/api/v1/exchange/", StringComparison.Ordinal) =>
                Authorize(permissions, "exchange:admin", () => FakeExchange.Answer(request, p)),
            _ => FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found"),
        };

        if (request.Headers.TryGetValues("X-Correlation-Id", out IEnumerable<string>? correlation))
        {
            response.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        }

        return response;
    }

    private static string? ProductSummary(FakeOrders orders, string id) => orders.ProductSummary(id) ?? Listed(id);

    /// <summary>The recorded listing's row for <paramref name="id"/>, or null when the listing holds none.</summary>
    private static string? Listed(string id)
    {
        using JsonDocument listing = JsonDocument.Parse(Products);

        foreach (JsonElement row in listing.RootElement.GetProperty("items").EnumerateArray())
        {
            if (string.Equals(row.GetProperty("productId").GetString(), id, StringComparison.OrdinalIgnoreCase))
            {
                return row.GetRawText();
            }
        }

        return null;
    }

    /// <summary>
    /// Inventory behind its route. A write answers 204 for any id, as the live PUT did although the document says
    /// 200: both end in the same ToHttpResult. A read is <see cref="StockCount"/>'s: a published product answers once
    /// a write has set its count, the recorded one until a write replaces its count, any other read is the live 404.
    /// </summary>
    private static HttpResponseMessage Inventory(FakeOrders orders, HttpRequestMessage request, string path)
    {
        string method = request.Method.Method;
        Match stock = StockPath().Match(path);
        Match reservation = ReservationPath().Match(path);

        return (method, stock.Success, reservation.Success) switch
        {
            ("PUT", true, _) => Stocked(orders, stock.Groups["id"].Value, request),
            ("GET", true, _) when StockCount(orders, stock.Groups["id"].Value) is { } count =>
                FakeHttp.Json(HttpStatusCode.OK, StockBody(stock.Groups["id"].Value, count)),
            ("GET", _, true) when reservation.Groups["action"].Value == ""
                && reservation.Groups["id"].Value == PlacedOrderId
                && !orders.HasPlaced(PlacedOrderId) => FakeHttp.Json(HttpStatusCode.OK, Reservation),
            ("GET", _, true) when reservation.Groups["action"].Value == "" && orders.ReservedProduct(reservation.Groups["id"].Value) is { } product =>
                FakeHttp.Json(
                    HttpStatusCode.OK,
                    Reservation.Replace(PlacedOrderId, reservation.Groups["id"].Value, StringComparison.Ordinal)
                        .Replace(StockedProductId, product, StringComparison.Ordinal)),
            // A release or reinstate is answered for a reservation the fake holds, and changes nothing.
            ("POST", _, true) when reservation.Groups["action"].Value != ""
                && Holds(orders, reservation.Groups["id"].Value) =>
                new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found"),
        };
    }

    /// <summary>
    /// Privacy's three routes behind <c>privacy:erase</c>. A subject id that is no Guid, or is empty, is the validator's
    /// 400; a request id the fake never raised is <c>erasure_request.not_found</c>, and a reissue of a closed one is
    /// <c>erasure_request.closed</c>, the 404 and 422 that <c>ErasureRequestErrors</c> words (blueprint-backend
    /// <c>Privacy.Application/ErasureRequests/ErasureRequestErrors.cs</c>).
    /// </summary>
    private static HttpResponseMessage Privacy(FakeErasures erasures, HttpRequestMessage request, string path)
    {
        Match route = ErasurePath().Match(path);

        if (!route.Success)
        {
            return FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found");
        }

        string method = request.Method.Method;
        bool hasId = Guid.TryParse(route.Groups["id"].Value, out Guid id);
        bool reissue = route.Groups["action"].Value != "";

        return (method, hasId, reissue) switch
        {
            ("POST", false, _) when route.Groups["id"].Value == "" =>
                FakeHttp.Body(request)?.Get("subjectId") is { ValueKind: JsonValueKind.String } subject
                && Guid.TryParse(subject.GetString(), out Guid subjectId)
                && subjectId != Guid.Empty
                    ? FakeHttp.Json(HttpStatusCode.OK, $"\"{erasures.Raise(subjectId)}\"")
                    : FakeHttp.RecordedProblem(
                        HttpStatusCode.BadRequest,
                        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more """
                        + """validation errors occurred.","status":400,"errors":{"SubjectId":["'Subject Id' must """
                        + """not be empty."]}}"""),
            ("GET", true, false) => erasures.Read(id) is { } view
                ? FakeHttp.Json(HttpStatusCode.OK, view)
                : FakeHttp.RecordedProblem(HttpStatusCode.NotFound, ErasureNotFound),
            ("POST", true, true) => erasures.Reissue(id) switch
            {
                Reissued.Asked => new HttpResponseMessage(HttpStatusCode.NoContent),
                Reissued.Closed => Rule(
                    "erasure_request.closed",
                    "The request has closed, so it no longer holds the subject to ask about."),
                _ => FakeHttp.RecordedProblem(HttpStatusCode.NotFound, ErasureNotFound),
            },
            _ => FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found"),
        };
    }

    /// <summary>The payment of an order the fake placed, else the recorded one until an order takes its id.</summary>
    private static HttpResponseMessage Payments(FakeOrders orders, string path)
    {
        Match payment = PaymentPath().Match(path);
        string id = payment.Groups["id"].Value;
        string? body = orders.Payment(id) ?? (id == PlacedOrderId ? Payment : null);

        return payment.Success && body is not null
            ? FakeHttp.Json(HttpStatusCode.OK, body)
            : FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found");
    }

    /// <summary>
    /// ADR-235's action read: blueprint-backend's <c>PaymentEndpoints</c> answers only a pending payment's own payer,
    /// as <c>no-store</c>. No fake order holds a pending action (<see cref="Payment"/> is <c>Authorised</c>), so
    /// every Guid gets that endpoint's 404, and any other segment the bare 404 of a path with no route.
    /// </summary>
    private static HttpResponseMessage PaymentAction(string segment)
    {
        HttpResponseMessage response = FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found");

        if (Guid.TryParse(Uri.UnescapeDataString(segment), out _))
        {
            response.Headers.CacheControl = new() { NoStore = true };
        }

        return response;
    }

    /// <summary>
    /// The gateway's policy is passed first, so the route is the BFF's to match: a segment that is no Guid gets the
    /// bare 404 of a path with no route, and one that is gets the order as the BFF writes its id, in lower case.
    /// </summary>
    private static HttpResponseMessage OrderRead(FakeOrders orders, string segment) =>
        !Guid.TryParse(Uri.UnescapeDataString(segment), out Guid id) ? FakeHttp.Problem(
            HttpStatusCode.NotFound,
            "Not Found")
        : orders.Detail(id.ToString("D")) is { } detail ? FakeHttp.Json(HttpStatusCode.OK, detail)
        : FakeHttp.RecordedProblem(HttpStatusCode.NotFound, OrderNotFound);

    /// <summary>The amount the body publishes at, which the fake keeps so an order for it can end as the amount scripts (<see cref="FakeOrders.DeclinedMinorUnits"/>).</summary>
    private static HttpResponseMessage Published(FakeOrders orders, HttpRequestMessage request, string imageEdgeUrl)
    {
        JsonElement? body = FakeHttp.Body(request);
        decimal amount = body?.Get("amount") is { ValueKind: JsonValueKind.Number } n && n.TryGetDecimal(out decimal read) ? read : 0m;
        string name = body?.Get("name") is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } given ? given : "Walnut desk";

        if (body?.Get("imageKey") is not { ValueKind: JsonValueKind.String } image)
        {
            return FakeHttp.Json(HttpStatusCode.OK, $"\"{orders.Publish(amount, name)}\"");
        }

        // The key must be one this seller's upload returned (§10.8): the BFF's shape, under the caller's own prefix.
        string key = image.GetString()!;
        Match shape = UploadKeyShape().Match(key);

        if (!shape.Success || shape.Groups["seller"].Value != Seller(request))
        {
            return Rule("product.image_key_invalid", "The image key is not one this seller's upload returned.");
        }

        if (orders.Stored(key) is not { } isImage)
        {
            return Rule("product.image_not_uploaded", "No image has been uploaded under that key.");
        }

        if (!isImage)
        {
            return Rule("product.image_not_an_image", "The uploaded file is not the image its content type declares.");
        }

        // Derived from the upload's key, so a retried publish copies to the same place (§10.8).
        string productKey = "products/" + key["uploads/".Length..];
        orders.ServeImage(productKey);

        return FakeHttp.Json(
            HttpStatusCode.OK,
            $"\"{orders.Publish(amount, name, $"{imageEdgeUrl.TrimEnd('/')}/{productKey}")}\"");
    }

    /// <summary>
    /// §10.8's upload endpoint: a pre-signed <c>PUT</c> for one key the server chose, under the caller's own prefix. The
    /// signature is a placeholder the fake store looks for; the headers are the two it signs.
    /// </summary>
    private static HttpResponseMessage ImageUpload(FakeOrders orders, HttpRequestMessage request, string objectStoreUrl)
    {
        JsonElement? body = FakeHttp.Body(request);
        string? contentType = body?.Get("contentType") is { ValueKind: JsonValueKind.String } type ? type.GetString() : null;
        long? size = body?.Get("sizeBytes") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out long read) ? read : null;

        if (contentType is null || !ImageExtensions.TryGetValue(contentType, out string? extension) || size is not (> 0 and <= MaxImageBytes))
        {
            return FakeHttp.RecordedProblem(
                HttpStatusCode.BadRequest,
                """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation """
                + """errors occurred.","status":400}""");
        }

        string key = $"uploads/{Seller(request)}/{Guid.CreateVersion7():D}.{extension}";

        return FakeHttp.Json(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(new
            {
                uploadUrl = $"{objectStoreUrl.TrimEnd('/')}/{FakeObjectStore.Bucket}/{key}"
                    + "?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Expires=300"
                    + "&X-Amz-SignedHeaders=content-length%3Bcontent-type%3Bhost&X-Amz-Signature=fake",
                headers = new Dictionary<string, string>
                {
                    ["Content-Type"] = contentType,
                    ["Content-Length"] = size.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                },
                key,
                expiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
            }));
    }

    /// <summary>§10.9's saved address: the caller's own, trimmed, the country upper case, and refused where a required line is empty or the country is not two letters.</summary>
    private static HttpResponseMessage SavedAddress(FakeOrders orders, HttpRequestMessage request)
    {
        JsonElement? body = FakeHttp.Body(request);
        string? Line(string name) => body?.Get(name) is { ValueKind: JsonValueKind.String } v ? v.GetString()?.Trim() : null;

        string? line1 = Line("line1");
        string? line2 = Line("line2");
        string? city = Line("city");
        string? postalCode = Line("postalCode");
        string? country = Line("country");

        if (string.IsNullOrEmpty(line1) || string.IsNullOrEmpty(city) || string.IsNullOrEmpty(postalCode)
            || country is not { Length: 2 } || !country.All(char.IsAsciiLetter))
        {
            return FakeHttp.RecordedProblem(
                HttpStatusCode.BadRequest,
                """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation """
                + """errors occurred.","status":400}""");
        }

        string saved = JsonSerializer.Serialize(new
        {
            line1,
            line2 = string.IsNullOrEmpty(line2) ? null : line2,
            city,
            postalCode,
            country = country.ToUpperInvariant(),
        });
        orders.SaveAddress(Seller(request), saved);

        return FakeHttp.Json(HttpStatusCode.OK, saved);
    }

    /// <summary>
    /// The caller's id as the fake gives one: the token carries no <c>sub</c>, so a stable Guid is made of the username,
    /// and an unreadable token is the zero Guid. The real subject is the realm's; a seller prefix only has to be the caller's own.
    /// </summary>
    private static string Seller(HttpRequestMessage request)
    {
        if (request.Headers.Authorization?.Parameter is { } token)
        {
            try
            {
                JsonElement claims = JwtPayload.Decode(token);

                if (claims.ValueKind == JsonValueKind.Object
                    && claims.TryGetProperty("preferred_username", out JsonElement user)
                    && user.ValueKind == JsonValueKind.String)
                {
                    return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(user.GetString()!)).AsSpan(0, 16)).ToString("D");
                }
            }
            catch (FormatException)
            {
            }
        }

        return Guid.Empty.ToString("D");
    }

    /// <summary>
    /// Whether the fake holds the reservation: the recorded order's until an order takes its id, or one an order it
    /// placed made.
    /// </summary>
    private static bool Holds(FakeOrders orders, string orderId) =>
        (orderId == PlacedOrderId && !orders.HasPlaced(orderId)) || orders.ReservedProduct(orderId) is not null;

    /// <summary>What a stock read reports: the fake's count, else the recorded 10 for the recorded product.</summary>
    private static decimal? StockCount(FakeOrders orders, string productId) =>
        orders.OnHandOf(productId)
        ?? (string.Equals(productId, StockedProductId, StringComparison.OrdinalIgnoreCase) ? 10m : null);

    private static string StockBody(string productId, decimal available)
    {
        string count = available.ToString(CultureInfo.InvariantCulture);

        return Stock
            .Replace("\"available\":10", $"\"available\":{count}", StringComparison.Ordinal)
            .Replace(StockedProductId, productId, StringComparison.Ordinal);
    }

    /// <summary>blueprint-backend's <c>StockBatch.MaxOnHand</c>, the most a stock write accepts.</summary>
    private const decimal MaxOnHand = 1_000_000_000m;

    /// <summary>
    /// Stores the write's <c>onHand</c>, or refuses it as blueprint-backend's <c>SetOnHandValidator</c> does: absent,
    /// negative, above its ceiling, or with more than three decimal places.
    /// </summary>
    private static HttpResponseMessage Stocked(FakeOrders orders, string productId, HttpRequestMessage request)
    {
        if (OnHand(FakeHttp.Body(request)?.Get("onHand")) is not { } count
            || count is < 0 or > MaxOnHand || decimal.Round(count, 3) != count)
        {
            return FakeHttp.RecordedProblem(
                HttpStatusCode.BadRequest,
                """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","status":400,""" +
                """ "title":"One or more validation errors occurred."}""");
        }

        orders.Stock(productId, count);

        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    /// <summary>The written count, a number or the numeric string the platform's JSON options also read.</summary>
    private static decimal? OnHand(JsonElement? written) => written switch
    {
        { ValueKind: JsonValueKind.Number } number when number.TryGetDecimal(out decimal count) => count,
        { ValueKind: JsonValueKind.String } text when decimal.TryParse(
            text.GetString(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out decimal count) => count,
        _ => null,
    };

    private static HttpResponseMessage Placed(FakeOrders orders, HttpRequestMessage request)
    {
        JsonElement? body = FakeHttp.Body(request);
        string? product = null;

        if (body?.Get("items") is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() > 0)
        {
            product = items[0].Get("productId") is { ValueKind: JsonValueKind.String } id ? id.GetString() : null;
        }

        // run-locally.md: the carrier's answer is scripted by the delivery postal code, the one field of the order it sees.
        JsonElement? postalCode = body?.Get("shippingAddress")?.Get("postalCode");
        string? code = postalCode is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

        string? correlationId = request.Headers.TryGetValues(CorrelationId.Header, out IEnumerable<string>? ids) ? ids.FirstOrDefault() : null;

        return FakeHttp.Json(HttpStatusCode.OK, $"\"{orders.Place(product, code, correlationId)}\"");
    }

    private static HttpResponseMessage Cancelled(FakeOrders orders, string orderId)
    {
        return orders.Cancel(orderId) == CancelOutcome.AlreadyShipped
            ? FakeHttp.RecordedProblem(HttpStatusCode.UnprocessableEntity, AlreadyShipped)
            : new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// The packing calls on a stack whose packing step is off (<see cref="FakeOrders.Packed"/>): no order is ever a
    /// packer's to claim, and marking one packed changes nothing where it already is. The refusals are
    /// blueprint-backend's <c>OrderErrors</c>.
    /// </summary>
    private static HttpResponseMessage Packing(FakeOrders orders, Match call) =>
        orders.Packed(call.Groups["id"].Value) is not { } packed
            ? FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found")
        : call.Groups["action"].Value == "claim"
            ? Rule("order.not_claimable", "Only a confirmed order can be claimed for packing.")
        : packed ? new HttpResponseMessage(HttpStatusCode.NoContent)
        : Rule("order.not_packable", "The order is not in a state that can be packed.");

    /// <summary>The platform's refusal of a cancel after despatch, as run-locally.md ("After despatch there is nothing to compensate") observed it live.</summary>
    private const string AlreadyShipped = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.21","title":"Unprocessable Entity","status":422,"code":"order.already_shipped","detail":"An order that has already shipped cannot be cancelled; raise a return instead."}
        """;

    // The route policy comes first on the platform, whatever the destination goes on to serve (GatewayRoutes owns the
    // table), so a path the fake does not model still answers 401 with no token. Null admits the call.
    private static HttpResponseMessage? EdgePolicy(string policy, string[]? permissions) =>
        permissions is null && policy != "anonymous" && policy != GatewayRoutes.NoRoute
            ? FakeHttp.Problem(HttpStatusCode.Unauthorized, "Unauthorized")
        : permissions is not null && policy.Contains(':', StringComparison.Ordinal) && !permissions.Contains(policy)
            ? FakeHttp.Problem(HttpStatusCode.Forbidden, "Forbidden")
        : null;

    private static HttpResponseMessage Authorize(
        string[]? permissions,
        string? required,
        Func<HttpResponseMessage> allowed) =>
        permissions is null ? FakeHttp.Problem(HttpStatusCode.Unauthorized, "Unauthorized")
        : required is not null && !permissions.Contains(required) ? FakeHttp.Problem(
            HttpStatusCode.Forbidden,
            "Forbidden")
        : allowed();

    /// <summary>
    /// The token's <c>permission</c> claim, read as <see cref="IdentityEndpoints.Permissions"/> reads it, so a bare
    /// string is one grant as the realm's multivalued mapper writes it; null when there is no readable bearer token.
    /// A pasted token's payload may be any JSON: one that is not an object is unreadable.
    /// </summary>
    internal static string[]? Permissions(HttpRequestMessage request)
    {
        // Authentication schemes ignore case (RFC 9110 §11.1), as the gateway's JWT bearer handler does.
        if (request.Headers.Authorization is not { Scheme: string scheme, Parameter: string token }
            || !scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        JsonElement claims;

        try
        {
            claims = JwtPayload.Decode(token);
        }
        catch (FormatException)
        {
            return null;
        }

        if (claims.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return IdentityEndpoints.Permissions(claims);
    }
}
