using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Admin.Host.Fakes;

/// <summary>
/// Exchange's routes behind <c>exchange:admin</c>, as <c>exchange-api</c> answered them on 2026-12-23 from an empty
/// database in the Compose model's own state: no ERP named, so nothing has been read, sent or refused. A problem body
/// leaves out the per-request members (<c>instance</c>, <c>traceId</c>, <c>correlationId</c>).
/// </summary>
internal static partial class FakeExchange
{
    private const string Status = """{"on":false,"flows":[],"ordersWaiting":0,"sales":[]}""";

    private const string EmptyPage = """{"items":[],"nextCursor":null}""";

    private const string UnknownFlow = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.",
        "status":400,"errors":{"Flow":["'Flow' must be one of: products, prices, stock."]}}
        """;

    private const string Unreadable = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Bad Request","status":400,
        "detail":"The request could not be read as this endpoint expects it, so nothing was done.",
        "code":"request.unreadable"}
        """;

    private const string DocumentNotFound = """
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,
        "detail":"There is no such document.","code":"exchange.document_not_found"}
        """;

    [GeneratedRegex("^/api/v1/exchange/documents/(?<id>[^/]+)/(resend|close)$")]
    private static partial Regex DocumentPath();

    [GeneratedRegex("[?&]flow=(?<flow>[^&]*)", RegexOptions.IgnoreCase)]
    private static partial Regex FlowQuery();

    public static HttpResponseMessage Answer(HttpRequestMessage request, string path) =>
        (request.Method.Method, path) switch
        {
            ("GET", "/api/v1/exchange/status") => FakeHttp.Json(HttpStatusCode.OK, Status),
            ("GET", "/api/v1/exchange/refusals") => Refusals(request.RequestUri!.Query),
            ("GET", "/api/v1/exchange/documents") => FakeHttp.Json(HttpStatusCode.OK, EmptyPage),
            ("POST", "/api/v1/exchange/full") => Full(FakeHttp.Body(request)),
            ("POST", _) when DocumentPath().Match(path) is { Success: true } document
                && Guid.TryParse(Uri.UnescapeDataString(document.Groups["id"].Value), out _) =>
                FakeHttp.RecordedProblem(HttpStatusCode.NotFound, DocumentNotFound),
            _ => FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found"),
        };

    private static HttpResponseMessage Refusals(string query) =>
        FlowQuery().Match(query) is { Success: true } flow && !IsFlow(Uri.UnescapeDataString(flow.Groups["flow"].Value))
            ? FakeHttp.RecordedProblem(HttpStatusCode.BadRequest, UnknownFlow)
            : FakeHttp.Json(HttpStatusCode.OK, EmptyPage);

    /// <summary>The flow is checked before the switch, as the service's validator runs before its handler.</summary>
    private static HttpResponseMessage Full(JsonElement? body)
    {
        if (body is null)
        {
            return FakeHttp.RecordedProblem(HttpStatusCode.BadRequest, Unreadable);
        }

        return body.Value.Get("flow") switch
        {
            null or { ValueKind: JsonValueKind.Null } => Off(),
            { ValueKind: JsonValueKind.String } flow => IsFlow(flow.GetString()!)
                ? Off()
                : FakeHttp.RecordedProblem(HttpStatusCode.BadRequest, UnknownFlow),
            _ => FakeHttp.RecordedProblem(HttpStatusCode.BadRequest, Unreadable),
        };
    }

    private static HttpResponseMessage Off() =>
        FakeGateway.Rule("exchange.off", "This deployment exchanges with no ERP.");

    private static bool IsFlow(string name) => name is "products" or "prices" or "stock";
}
