using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Host.Fakes;
using Shouldly;

namespace Admin.Host.Tests.Drift;

/// <summary>What <see cref="FakeRefunds"/> copies, each read at the backend symbol its citation names.</summary>
public sealed partial class RefundDriftTests
{
    private static readonly string[] Payments = ["src", "Services", "Payments", "Payments.Application"];

    private static readonly string[] Refunds = [.. Payments, "Refunds", "RefundPayment"];

    /// <summary>Listed whole, so a rule added there fails here until the fake has it.</summary>
    [Fact]
    public void The_validators_rules_and_messages_are_the_backends()
    {
        string validator = Backend.Read([.. Refunds, "RefundPaymentValidator.cs"]);

        Rule().Matches(validator).Select(m => m.Groups[1].Value)
            .ShouldBe(["OrderId", "RefundId", "Sequence", "Currency", "Amount", "Lines", "Reason"]);
        validator.ShouldContain("RuleFor(c => c.OrderId).NotEmpty();");
        validator.ShouldContain("RuleFor(c => c.RefundId).NotEmpty();");
        validator.ShouldContain("RuleFor(c => c.Sequence).GreaterThanOrEqualTo(0);");
        validator.ShouldContain(".When(c => RefundPaymentRules.IsCurrency(c.Currency))");
        Message().Matches(validator).Select(m => m.Groups[1].Value)
            .ShouldBe(
            [
                FakeRefunds.CurrencyMessage,
                FakeRefunds.AmountMessage,
                FakeRefunds.LinesMessage,
                FakeRefunds.ReasonMessage,
            ]);
    }

    [Fact]
    public void What_each_rule_accepts_is_the_backends()
    {
        string rules = Backend.Read([.. Refunds, "RefundPaymentRules.cs"]);
        string amounts = Backend.Read([.. Payments, "PaymentAmounts.cs"]);
        string visible = Backend.Read("src", "BuildingBlocks", "Common.Domain", "VisibleText.cs");
        string ceiling = FakeRefunds.AmountCeiling.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '_');

        rules.ShouldContain("currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper);");
        rules.ShouldContain("amount > 0m &&");
        rules.ShouldContain("amount < PaymentAmounts.Ceiling &&");
        rules.ShouldContain("PaymentAmounts.ToMinorUnits(amount, currency) is not null;");
        rules.ShouldContain("ThirdPartyText.Recordable(reason, ProviderLimits.MaxReasonLength);");
        rules.ShouldContain("lines.Count <= OrderLimits.MaxLines &&");
        rules.ShouldContain("lines.All(l => IsLine(l, currency)) &&");
        rules.ShouldContain("lines.Select(l => l.LineId).Distinct().Count() == lines.Count &&");
        rules.ShouldContain("lines.Sum(l => l.Amount) <= amount);");
        rules.ShouldContain("line.LineId != Guid.Empty &&");
        rules.ShouldContain("line.Quantity is > 0m and < PaymentAmounts.Ceiling &&");
        rules.ShouldContain("decimal.Round(line.Quantity, UnitsOfMeasure.MaxDecimalPlaces) == line.Quantity &&");
        rules.ShouldContain("line.Amount is >= 0m and < PaymentAmounts.Ceiling &&");
        Backend.Read("src", "BuildingBlocks", "Common.Contracts", "Ordering", "V1", "OrderLimits.cs")
            .ShouldContain($"public const int MaxLines = {FakeRefunds.MaxLines};");
        Backend.Read("src", "BuildingBlocks", "Common.Domain", "UnitsOfMeasure.cs")
            .ShouldContain($"public const int MaxDecimalPlaces = {FakeRefunds.MaxQuantityPlaces};");
        amounts.ShouldContain($"public const decimal Ceiling = {ceiling}m;");
        amounts.ShouldContain("minor == decimal.Truncate(minor) && minor <= long.MaxValue");
        Backend.Read([.. Payments, "Provider", "ProviderLimits.cs"])
            .ShouldContain($"public const int MaxReasonLength = {FakeRefunds.MaxReasonLength};");
        visible.ShouldContain("if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)");
        Category().Matches(visible).Select(m => m.Groups[1].Value)
            .ShouldBe(["Control", "Format", "LineSeparator", "ParagraphSeparator", "Surrogate", "OtherNotAssigned"]);
    }

    [Fact]
    public void Each_currencys_minor_units_are_the_backends()
    {
        string units = Backend.Read("src", "BuildingBlocks", "Common.Domain", "CurrencyMinorUnits.cs");
        Dictionary<int, string[]> declared = Arm().Matches(units).ToDictionary(
            m => int.Parse(m.Groups["places"].Value, CultureInfo.InvariantCulture),
            m => Code().Matches(m.Groups["codes"].Value).Select(c => c.Groups[1].Value).ToArray());

        units.ShouldContain($"public const int Default = {FakeRefunds.DefaultMinorUnits};");
        declared.Keys.ShouldBe(FakeRefunds.MinorUnits.Keys, ignoreOrder: true);

        foreach ((int places, string[] codes) in FakeRefunds.MinorUnits)
        {
            codes.ShouldBe(declared[places], ignoreOrder: true, customMessage: $"{places} places");
        }
    }

    [Fact]
    public void The_refusal_of_an_order_with_nothing_captured_is_the_backends()
    {
        string errors = Backend.Read([.. Refunds, "RefundErrors.cs"]);

        errors.ShouldContain($"\"{FakeRefunds.NothingCapturedCode}\"");
        errors.ShouldContain($"\"{FakeRefunds.NothingCapturedDetail}\"");
    }

    [Fact]
    public void The_answer_to_a_body_the_endpoint_cannot_read_is_the_backends()
    {
        string handler = Backend.Read("src", "BuildingBlocks", "Common.Web", "BadHttpRequestExceptionHandler.cs");

        handler.ShouldContain($"Detail = \"{FakeRefunds.UnreadableDetail}\"");
        handler.ShouldContain($"[\"code\"] = \"{FakeRefunds.UnreadableCode}\"");
    }

    /// <summary>An operation Payments maps and its recorded document lacks asks for a new recording.</summary>
    [Fact]
    public void The_recorded_payments_document_lists_every_operation_payments_maps()
    {
        string directory = Path.Combine(Backend.Dir, "src", "Services", "Payments", "Payments.Api", "Endpoints");
        string endpoints = string.Concat(Directory.EnumerateFiles(directory, "*.cs").Select(File.ReadAllText));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Backend.AdminRoot, "src", "Admin.Host", "Fakes", "fixtures", "openapi-payments.json")));
        string[] recorded =
        [
            .. document.RootElement.GetProperty("paths").EnumerateObject()
                .SelectMany(p => p.Value.EnumerateObject())
                .Select(o => o.Value.GetProperty("operationId").GetString()!),
        ];
        string[] mapped = [.. Named().Matches(endpoints).Select(m => m.Groups[1].Value)];

        mapped.ShouldNotBeEmpty("Payments no longer names its endpoints in a form this test can read");
        recorded.ShouldBe(mapped, ignoreOrder: true);
    }

    [GeneratedRegex(@"RuleFor\(c => c\.(\w+)\)")]
    private static partial Regex Rule();

    [GeneratedRegex("""\.WithMessage\("([^"]+)"\)""")]
    private static partial Regex Message();

    [GeneratedRegex(@"UnicodeCategory\.(\w+)")]
    private static partial Regex Category();

    [GeneratedRegex("""(?<codes>"[A-Z]{3}"(?:\s+or\s+"[A-Z]{3}")*)\s+=>\s+(?<places>\d)""")]
    private static partial Regex Arm();

    [GeneratedRegex("\"([A-Z]{3})\"")]
    private static partial Regex Code();

    [GeneratedRegex("""\.WithName\("([^"]+)"\)""")]
    private static partial Regex Named();
}
