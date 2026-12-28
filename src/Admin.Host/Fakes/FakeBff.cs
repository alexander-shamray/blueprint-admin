using System.Net;
using System.Net.Mime;
using System.Text;
using System.Text.Json.Nodes;
using Admin.Host.Config;

namespace Admin.Host.Fakes;

/// <summary>
/// The BFF itself, for a request sent to <see cref="AdminOptions.BffUrl"/> rather than through the gateway, as recorded
/// live on 2026-10-18 (run-locally.md, "Call the BFF directly (no gateway)"). A problem's <c>instance</c>,
/// <c>traceId</c> and RFC section anchor are left out, as the fakes' shared problem shape omits them on every host.
/// </summary>
internal static class FakeBff
{
    private const string BffPrefix = "/bff";

    public static async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        FakeOrders orders,
        AdminOptions options,
        CancellationToken cancellationToken)
    {
        string correlationId = request.Headers.TryGetValues("X-Correlation-Id", out IEnumerable<string>? sent) && sent.FirstOrDefault() is { Length: > 0 } id
            ? id
            : Guid.NewGuid().ToString("N");

        // The BFF maps its liveness and startup probes anonymous, as it does readiness, which every fake host already answers.
        HttpResponseMessage response = request.RequestUri!.AbsolutePath is "/health/live" or "/health/startup"
            ? FakeHttp.Json(HttpStatusCode.OK, """{"status":"Healthy"}""")
            : FakeGateway.Permissions(request) is null
            ? Unauthorized()
            : request.RequestUri!.AbsolutePath.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase)
                ? AsGatewayTwin(request, orders, options)
                : FakeHttp.Problem(HttpStatusCode.NotFound, "Not Found");

        response.Headers.Remove("X-Correlation-Id");
        response.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId);

        return await WithCorrelationId(response, correlationId, cancellationToken);
    }

    /// <summary>The BFF validates the bearer token itself, so a request with none is its own 401.</summary>
    private static HttpResponseMessage Unauthorized()
    {
        HttpResponseMessage response = FakeHttp.Problem(HttpStatusCode.Unauthorized, "Unauthorized");
        response.Headers.WwwAuthenticate.ParseAdd("Bearer");

        return response;
    }

    /// <summary>
    /// The gateway's answer for the same path under <c>/bff</c>, a prefix its route only strips
    /// (<see cref="Api.GatewayRoutes"/>); the request is put back as it came.
    /// </summary>
    private static HttpResponseMessage AsGatewayTwin(
        HttpRequestMessage request,
        FakeOrders orders,
        AdminOptions options)
    {
        Uri direct = request.RequestUri!;
        request.RequestUri = new UriBuilder(direct) { Path = BffPrefix + direct.AbsolutePath }.Uri;

        try
        {
            return FakeGateway.Send(request, orders, options);
        }
        finally
        {
            request.RequestUri = direct;
        }
    }

    private static async Task<HttpResponseMessage> WithCorrelationId(
        HttpResponseMessage response,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType != MediaTypeNames.Application.ProblemJson
            || JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) is not JsonObject problem)
        {
            return response;
        }

        problem["correlationId"] = correlationId;
        response.Content = new StringContent(
            problem.ToJsonString(),
            Encoding.UTF8,
            MediaTypeNames.Application.ProblemJson);

        return response;
    }
}
