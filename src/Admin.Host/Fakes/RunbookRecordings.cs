using System.Text.Json;

namespace Admin.Host.Fakes;

/// <summary>
/// The game day (run-locally.md, "Game day") in FakePlatform mode: <see cref="Catalogue"/> is entries of
/// <c>game_day.py --list --json</c> at the drift pin, with three of its runbooks' texts. A cause puts
/// its alert in <see cref="FakeStack.CausedAlerts"/>, which the fake Grafana answers firing; a restore clears it.
/// </summary>
public static class RunbookRecordings
{
    /// <summary>The arguments before the runbook, as <see cref="Runbooks.GameDayService.Spec"/> spells them.</summary>
    public const string Prefix = "-3.14 tools/game-day/game_day.py ";

    public static readonly string Catalogue = """""
[
  {
    "runbook": "contact-refused",
    "file": "contact-refused.md",
    "alerts": [
      "ContactReadRefused"
    ],
    "script": true,
    "phases": [
      {
        "alert": "ContactReadRefused",
        "impact": "data",
        "confirmation": "typed",
        "sustained": false,
        "fires_within_seconds": 300,
        "clears_within_seconds": 1980
      }
    ]
  },
  {
    "runbook": "error-rate",
    "file": "error-rate.md",
    "alerts": [
      "ErrorRateGateway",
      "ErrorRateService"
    ],
    "script": true,
    "phases": [
      {
        "alert": "ErrorRateGateway",
        "impact": "outage",
        "confirmation": "confirm",
        "sustained": true,
        "fires_within_seconds": 510,
        "clears_within_seconds": 1080
      },
      {
        "alert": "ErrorRateService",
        "impact": "outage",
        "confirmation": "confirm",
        "sustained": true,
        "fires_within_seconds": 510,
        "clears_within_seconds": 1080
      }
    ]
  },
  {
    "runbook": "order-review",
    "file": "order-review.md",
    "alerts": [
      "OrdersAwaitingReview"
    ],
    "script": false,
    "reason": "its rule is in awaiting-signal.yaml, which the Compose Prometheus does not load (§13.6)"
  },
  {
    "runbook": "outbox-growth",
    "file": "outbox-growth.md",
    "alerts": [
      "OutboxGrowth"
    ],
    "script": true,
    "phases": [
      {
        "alert": "OutboxGrowth",
        "impact": "outage",
        "confirmation": "confirm",
        "sustained": true,
        "fires_within_seconds": 840,
        "clears_within_seconds": 840
      }
    ]
  },
  {
    "runbook": "payment-collection-overdue",
    "file": "payment-collection-overdue.md",
    "alerts": [
      "PaymentCollectionOverdue"
    ],
    "script": true,
    "phases": [
      {
        "alert": "PaymentCollectionOverdue",
        "impact": "none",
        "confirmation": "none",
        "sustained": false,
        "fires_within_seconds": 180,
        "clears_within_seconds": 180
      }
    ]
  },
  {
    "runbook": "stuck-saga",
    "file": "stuck-saga.md",
    "alerts": [
      "StuckProcess"
    ],
    "script": true,
    "phases": [
      {
        "alert": "StuckProcess",
        "impact": "none",
        "confirmation": "none",
        "sustained": false,
        "fires_within_seconds": 180,
        "clears_within_seconds": 180
      }
    ]
  }
]
""""";

    /// <summary>
    /// The runbooks the fake holds the text of, each embedded whole as blueprint-backend has it at the drift pin.
    /// </summary>
    internal static readonly string[] Held = ["outbox-growth", "error-rate", "contact-refused"];

    /// <summary>The recorded runbook, or null for one the fake holds no text of: the host then says so, as it does for a missing file.</summary>
    public static string? Markdown(string name)
    {
        if (!Held.Contains(name, StringComparer.Ordinal))
        {
            return null;
        }

        using Stream stream = typeof(RunbookRecordings).Assembly.GetManifestResourceStream($"runbook-{name}.md")!;
        using StreamReader reader = new(stream);

        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>
    /// What the scripted <c>py</c> prints for <c>RUNBOOK --cause [--phase ALERT]</c> and <c>RUNBOOK --restore</c>, after putting the
    /// alerts in the state the tool would. The first phase is the default, as it is in the tool. The lines are the ones
    /// <c>tools/game-day/game_day.py</c> prints (<c>cause_only</c>, <c>restore_only</c>, <c>verdict</c>), read from its source on
    /// 2026-10-28, and the console's countdown reads them (<c>game-day-lines.ts</c>). The fake's alert answers at once where the
    /// tool's takes its window, and a restore says <c>firing</c> for an alert the cause had put there, as the tool does.
    /// </summary>
    public static IEnumerable<string> Run(IReadOnlyList<string> arguments, FakeStack stack)
    {
        string runbook = arguments.Count > 0 ? arguments[0] : "";
        Phase[] phases = PhasesOf(runbook);

        if (arguments.Contains("--cause", StringComparer.Ordinal))
        {
            int at = arguments.ToList().IndexOf("--phase");
            string? chosen = at >= 0 && at + 1 < arguments.Count ? arguments[at + 1] : phases.FirstOrDefault()?.Alert;
            Phase? phase = phases.FirstOrDefault(p => p.Alert == chosen);

            if (phase is null)
            {
                return [$"FINDING: {runbook} has no phase {chosen}", "game day: cause FAILED in 0m01s"];
            }

            stack.Cause([phase.Alert]);

            string causing = $"{runbook}: causing {phase.Alert}; it fires within {phase.FiresWithinSeconds}s once caused";

            return phase.Sustained
                ?
                [
                    causing,
                    $"{phase.Alert}: the cause is running in the background (pid {BackgroundPid}); --restore ends it",
                    "game day: cause OK in 0m05s"
                ]
                : [causing, "game day: cause OK in 0m05s"];
        }

        IReadOnlySet<string> caused = stack.CausedAlerts;
        string[] lines = [.. phases.Select(p =>
            $"{p.Alert} is {(caused.Contains(p.Alert) ? "firing" : "inactive")} after the restore"
            + (SettlesOnItsOwn.Contains(runbook) ? $"; its window clears it within {p.ClearsWithinSeconds}s" : string.Empty))];

        stack.Restore(phases.Select(p => p.Alert));

        return [.. lines, "game day: restore OK in 0m04s"];
    }

    /// <summary>The pid a sustained cause's background child reports; a number the console only displays.</summary>
    private const int BackgroundPid = 4242;

    /// <summary>
    /// The runbooks whose scenario gives a phase a <c>SETTLE</c> of its own, which the restore's line then names
    /// (<c>tools/game-day/scenarios/</c>): the others print no window, and the listing's <c>clears_within_seconds</c> is their deadline.
    /// </summary>
    private static readonly HashSet<string> SettlesOnItsOwn = new(StringComparer.Ordinal)
    {
        "contact-refused",
        "error-rate"
    };

    private static readonly JsonSerializerOptions ToolJson = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static readonly Lazy<Dictionary<string, Phase[]>> Listed = new(() =>
        (JsonSerializer.Deserialize<Row[]>(Catalogue, ToolJson) ?? []).ToDictionary(
            r => r.Runbook,
            r => r.Phases ?? [],
            StringComparer.Ordinal));

    /// <summary>The phases the <see cref="Catalogue"/> lists for a runbook, the one owner of their alerts and windows here.</summary>
    private static Phase[] PhasesOf(string runbook) => Listed.Value.GetValueOrDefault(runbook) ?? [];

    private sealed record Row(string Runbook, Phase[]? Phases);

    private sealed record Phase(string Alert, bool Sustained, int FiresWithinSeconds, int ClearsWithinSeconds);
}
