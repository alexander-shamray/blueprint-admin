using System.Text.Json;

namespace Admin.Host.Tests.Drift;

/// <summary>A backend dashboard's query panels, read from the pinned clone, as a drift check compares them.</summary>
internal static class Dashboards
{
    /// <summary>What Grafana's "All" puts where a dashboard writes <c>$service</c>, the form the copies hold.</summary>
    private const string AllServices = ".+";

    /// <summary>Every panel with queries, at any depth: a collapsed row holds its panels inside itself.</summary>
    public static JsonElement[] QueryPanels(string file)
    {
        using JsonDocument dashboard = JsonDocument.Parse(Backend.Read("deploy", "observability", "dashboards", file));
        List<JsonElement> found = [];
        Walk(dashboard.RootElement.GetProperty("panels"), found);

        return [.. found];
    }

    /// <summary>A panel's query expressions, with <c>$service</c> at "All".</summary>
    public static string[] Expressions(JsonElement panel) =>
        [.. panel.GetProperty("targets").EnumerateArray()
            .Select(t => t.GetProperty("expr").GetString()!)
            .Select(e => e.Replace("$service", AllServices, StringComparison.Ordinal))];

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
