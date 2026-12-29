using System.Net;
using System.Text;
using Admin.Host.Config;
using Admin.Host.Telemetry;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace Admin.Host.Tests.Telemetry;

/// <summary>A Grafana whose datasource list names Prometheus, and whose queries a test answers by PromQL.</summary>
internal static class PrometheusScript
{
    public const string Datasources =
        """[{"uid":"loki","type":"loki"},{"uid":"tempo","type":"tempo"},{"uid":"prometheus","type":"prometheus"}]""";

    public static HttpResponseMessage FakeJson(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    public static string Vector(params string[] series) =>
        $$$"""{"status":"success","data":{"resultType":"vector","result":[{{{string.Join(',', series)}}}]}}""";

    public static string Series(string service, string value) =>
        $$$"""{"metric":{"service_name":"{{{service}}}"},"value":[1789532580,"{{{value}}}"]}""";

    /// <summary>A series the 422 panel splits by route.</summary>
    public static string Series(string service, string route, string value) =>
        Labelled(service, "http_route", route, value);

    /// <summary>A series the price-holds panel splits by outcome, which names no service.</summary>
    public static string Outcome(string outcome, string value) =>
        $$$"""{"metric":{"outcome":"{{{outcome}}}"},"value":[1,"{{{value}}}"]}""";

    /// <summary>A series an outbox panel splits by lane.</summary>
    public static string Laned(string service, string lane, string value) => Labelled(service, "lane", lane, value);

    public static GrafanaClient Grafana(Func<string, HttpResponseMessage> prometheus) =>
        new(
            new HttpClient(new ScriptedHandler(request => request.RequestUri!.AbsolutePath == "/api/datasources"
                ? FakeJson(Datasources)
                : prometheus(PromQlIn(request)))),
            Options.Create(new AdminOptions()));

    /// <summary>
    /// Each query named answers its vector; any other answers an empty one, as Prometheus does for no series.
    /// Matched by exact text: the 401 and 422 queries differ from the request-rate one only inside the selector.
    /// </summary>
    public static Func<string, HttpResponseMessage> Answering(Dictionary<string, string> vectors) =>
        promQl => FakeJson(vectors.GetValueOrDefault(promQl) ?? Vector());

    /// <summary>The query as sent: <c>InstantQueryAsync</c> escapes it into one <c>query</c> parameter.</summary>
    private static string PromQlIn(HttpRequestMessage request) =>
        Uri.UnescapeDataString(request.RequestUri!.Query["?query=".Length..]);

    private static string Labelled(string service, string label, string labelValue, string value) =>
        $$$"""{"metric":{"service_name":"{{{service}}}","{{{label}}}":"{{{labelValue}}}"},"value":[1,"{{{value}}}"]}""";
}
