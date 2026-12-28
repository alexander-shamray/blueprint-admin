using System.Text.Json;
using Admin.Host.Fakes;
using Shouldly;

namespace Admin.Host.Tests.Fakes;

/// <summary>
/// What the scripted game-day tool prints, as <c>tools/game-day/game_day.py</c> words it (<c>GameDayDriftTests</c> holds those words
/// to the tool): the lines the Runbooks tile's countdown reads, with the windows the recorded listing gives.
/// </summary>
public sealed class RunbookRecordingsTests
{
    [Fact]
    public void A_cause_says_which_alert_it_causes_and_its_window_and_puts_it_in_the_state_it_fires_from()
    {
        FakeStack stack = new();

        string[] lines = [.. RunbookRecordings.Run(["outbox-growth", "--cause"], stack)];

        lines.ShouldBe(
        [
            "outbox-growth: causing OutboxGrowth; it fires within 840s once caused",
            "OutboxGrowth: the cause is running in the background (pid 4242); --restore ends it",
            "game day: cause OK in 0m05s",
        ]);
        stack.CausedAlerts.ShouldBe(["OutboxGrowth"]);
    }

    [Fact]
    public void A_cause_that_is_not_sustained_says_no_more_than_it_is_caused()
    {
        string[] lines = [.. RunbookRecordings.Run(["contact-refused", "--cause"], new FakeStack())];

        lines.ShouldBe(
            [
                "contact-refused: causing ContactReadRefused; it fires within 300s once caused",
                "game day: cause OK in 0m05s"
            ]);
    }

    [Fact]
    public void A_runbook_the_tool_scripts_with_no_confirmation_is_caused_with_its_listed_window()
    {
        FakeStack stack = new();

        string[] lines = [.. RunbookRecordings.Run(["stuck-saga", "--cause"], stack)];

        lines.ShouldBe(
            ["stuck-saga: causing StuckProcess; it fires within 180s once caused", "game day: cause OK in 0m05s"]);
        stack.CausedAlerts.ShouldBe(["StuckProcess"]);
        RunbookRecordings.Run(["payment-collection-overdue", "--cause"], stack).First()
            .ShouldBe("payment-collection-overdue: causing PaymentCollectionOverdue; it fires within 180s once caused");
    }

    [Fact]
    public void A_cause_of_the_second_phase_names_that_phase()
    {
        string[] lines = [.. RunbookRecordings.Run(
            ["error-rate", "--cause", "--phase", "ErrorRateService"],
            new FakeStack())];

        lines[0].ShouldBe("error-rate: causing ErrorRateService; it fires within 510s once caused");
    }

    [Fact]
    public void A_restore_says_each_phases_state_and_names_a_window_only_for_a_runbook_that_settles_on_its_own()
    {
        FakeStack stack = new();
        stack.Cause(["ErrorRateGateway", "OutboxGrowth"]);

        string[] settles = [.. RunbookRecordings.Run(["error-rate", "--restore"], stack)];
        string[] plain = [.. RunbookRecordings.Run(["outbox-growth", "--restore"], new FakeStack())];

        settles.ShouldBe(
        [
            "ErrorRateGateway is firing after the restore; its window clears it within 1080s",
            "ErrorRateService is inactive after the restore; its window clears it within 1080s",
            "game day: restore OK in 0m04s",
        ]);
        plain.ShouldBe(["OutboxGrowth is inactive after the restore", "game day: restore OK in 0m04s"]);
        stack.CausedAlerts.ShouldBe(["OutboxGrowth"]);
    }

    [Fact]
    public async Task Every_alert_the_catalogue_scripts_has_a_rule_in_the_rules_fixture_that_a_cause_fires()
    {
        string[] alerts = [.. JsonDocument.Parse(RunbookRecordings.Catalogue).RootElement.EnumerateArray()
            .Where(entry => entry.GetProperty("script").GetBoolean())
            .SelectMany(entry => entry.GetProperty("alerts").EnumerateArray().Select(a => a.GetString()!))];
        FakeStack stack = new();
        stack.Cause(alerts);

        using HttpResponseMessage response = FakeGrafana.Rules(stack);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using JsonDocument rules = JsonDocument.Parse(body);
        string[] firing = [.. rules.RootElement.GetProperty("data").GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("rules").EnumerateArray())
            .Where(r => r.GetProperty("state").GetString() == "firing")
            .Select(r => r.GetProperty("name").GetString()!)];

        alerts.ShouldNotBeEmpty();
        alerts.ShouldBeSubsetOf(firing);
    }
}
