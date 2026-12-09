using System.Text.Json;
using Admin.Host.Telemetry;
using Shouldly;

namespace Admin.Host.Tests.Drift;

/// <summary>
/// The outbox strip's queries against the outbox dashboard panels <see cref="OutboxSignals"/> copies. The strip copies
/// the lane-age, depth and delivery-lag panels only, so unlike the golden-signal strip it is not held to every panel.
/// </summary>
public sealed class OutboxSignalsDriftTests
{
    /// <summary>What Grafana's "All" puts where the dashboard writes <c>$service</c>; OutboxSignals copies that form.</summary>
    private const string AllServices = ".+";

    /// <summary>Keyed by panel id, because the titles carry the backend's alert names and targets.</summary>
    private static readonly Dictionary<int, string> Copied = new()
    {
        [2] = OutboxSignals.BrokerOldestAge,
        [3] = OutboxSignals.LocalOldestAge,
        [5] = OutboxSignals.PendingCount,
        [6] = OutboxSignals.AbandonedCount,
        [8] = OutboxSignals.DeliveryLagP95,
    };

    public static TheoryData<int> PanelIds => [.. Copied.Keys];

    [Theory]
    [MemberData(nameof(PanelIds))]
    public void The_panel_still_queries_what_the_strip_copied(int id)
    {
        JsonElement panel = QueryPanels().FirstOrDefault(p => p.GetProperty("id").GetInt32() == id);
        panel.ValueKind.ShouldNotBe(JsonValueKind.Undefined, $"outbox.json has no query panel {id}");

        string[] expressions = [.. panel.GetProperty("targets").EnumerateArray()
            .Select(t => t.GetProperty("expr").GetString()!.Replace("$service", AllServices, StringComparison.Ordinal))];

        expressions.ShouldBe([Copied[id]], panel.GetProperty("title").GetString());
    }

    [Fact]
    public void Every_copied_query_is_one_OutboxSignals_holds()
    {
        string[] held = [.. typeof(OutboxSignals).GetFields().Select(f => (string)f.GetRawConstantValue()!)];

        Copied.Values.Order(StringComparer.Ordinal).ShouldBe(held.Order(StringComparer.Ordinal));
    }

    /// <summary>Every panel with queries, at any depth: a collapsed row holds its panels inside itself.</summary>
    private static JsonElement[] QueryPanels()
    {
        using JsonDocument dashboard = JsonDocument.Parse(Backend.Read("deploy", "observability", "dashboards", "outbox.json"));
        List<JsonElement> found = [];
        Walk(dashboard.RootElement.GetProperty("panels"), found);

        return [.. found];
    }

    private static void Walk(JsonElement panels, List<JsonElement> found)
    {
        foreach (JsonElement panel in panels.EnumerateArray())
        {
            if (panel.TryGetProperty("targets", out JsonElement targets) && targets.GetArrayLength() > 0)
            {
                found.Add(panel.Clone());
            }

            if (panel.TryGetProperty("panels", out JsonElement nested))
            {
                Walk(nested, found);
            }
        }
    }
}
