using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Admin.Host.Fakes;

/// <summary>
/// ADR-258's refund, judged by blueprint-backend's <c>RefundPaymentValidator</c>. No fake payment is captured, so one
/// that passes is refused by <c>RefundErrors.NothingCaptured</c>. The 400 bodies are that route's own, without what
/// names one request: its <c>instance</c>, its trace and the <c>pointer</c> to an unreadable member.
/// </summary>
internal static class FakeRefunds
{
    internal const string NothingCapturedCode = "payment.refund.nothing_captured";
    internal const string NothingCapturedDetail = "The order has no captured payment to refund.";
    internal const string CurrencyMessage = "A currency is three upper-case letters.";
    internal const string AmountMessage = "An amount is above nothing and whole in its currency's minor units.";
    internal const string LinesMessage =
        "Lines are an order's, each once with a quantity, and come to no more than the refund.";
    internal const string ReasonMessage = "A reason is a short printable code.";

    /// <summary>FluentValidation's own words, the validator's <c>Sequence</c> rule naming none.</summary>
    internal const string SequenceMessage = "'Sequence' must be greater than or equal to '0'.";

    /// <summary><c>OrderLimits.MaxLines</c>.</summary>
    internal const int MaxLines = 100;

    /// <summary><c>UnitsOfMeasure.MaxDecimalPlaces</c>, the finest quantity a line holds.</summary>
    internal const int MaxQuantityPlaces = 3;

    /// <summary>What <c>BadHttpRequestExceptionHandler</c> answers for a body the endpoint cannot bind.</summary>
    internal const string UnreadableCode = "request.unreadable";
    internal const string UnreadableDetail =
        "The request could not be read as this endpoint expects it, so nothing was done.";

    /// <summary><c>ProviderLimits.MaxReasonLength</c>.</summary>
    internal const int MaxReasonLength = 100;

    /// <summary><c>PaymentAmounts.Ceiling</c>, the first amount the column cannot hold.</summary>
    internal const decimal AmountCeiling = 1_000_000_000_000_000m;

    /// <summary><c>CurrencyMinorUnits.Default</c>.</summary>
    internal const int DefaultMinorUnits = 2;

    /// <summary><c>CurrencyMinorUnits.Of</c>'s arms: the codes of each count of places but the default.</summary>
    internal static readonly IReadOnlyDictionary<int, string[]> MinorUnits = new Dictionary<int, string[]>
    {
        [0] =
        [
            "BIF",
            "CLP",
            "DJF",
            "GNF",
            "ISK",
            "JPY",
            "KMF",
            "KRW",
            "PYG",
            "RWF",
            "UGX",
            "UYI",
            "VND",
            "VUV",
            "XAF",
            "XOF",
            "XPF",
        ],
        [3] = ["BHD", "IQD", "JOD", "KWD", "LYD", "OMR", "TND"],
        [4] = ["CLF", "UYW"],
    };

    private const string Unreadable = $$"""
        {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Bad Request","status":400,
        "detail":"{{UnreadableDetail}}","code":"{{UnreadableCode}}"}
        """;

    /// <summary>The body is a string already in memory on this path, so the read does not wait on anything.</summary>
    public static HttpResponseMessage Answer(Guid orderId, HttpRequestMessage request)
    {
        if (Read(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "") is not { } refund)
        {
            return FakeHttp.RecordedProblem(HttpStatusCode.BadRequest, Unreadable);
        }

        Dictionary<string, string[]> errors = Validate(orderId, refund);

        return errors.Count == 0
            ? FakeGateway.Rule(NothingCapturedCode, NothingCapturedDetail)
            : FakeHttp.RecordedProblem(
                HttpStatusCode.BadRequest,
                JsonSerializer.Serialize(new
                {
                    type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                    title = "One or more validation errors occurred.",
                    status = 400,
                    errors,
                }));
    }

    /// <summary>Read as the endpoint binds it, so a member's case is ignored and an amount may be a string.</summary>
    private static Body? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Body>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string[]> Validate(Guid orderId, Body refund)
    {
        Dictionary<string, string[]> errors = [];

        if (orderId == Guid.Empty)
        {
            errors["OrderId"] = ["'Order Id' must not be empty."];
        }

        if (refund.RefundId == Guid.Empty)
        {
            errors["RefundId"] = ["'Refund Id' must not be empty."];
        }

        if (refund.Sequence < 0)
        {
            errors["Sequence"] = [SequenceMessage];
        }

        // The amount and the lines are judged only once the currency holds, whose minor units they are stated in.
        if (refund.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper))
        {
            errors["Currency"] = [CurrencyMessage];
        }
        else
        {
            if (!IsAmount(refund.Amount, currency))
            {
                errors["Amount"] = [AmountMessage];
            }

            if (!AreLines(refund.Lines, refund.Amount, currency))
            {
                errors["Lines"] = [LinesMessage];
            }
        }

        if (!IsReason(refund.Reason))
        {
            errors["Reason"] = [ReasonMessage];
        }

        return errors;
    }

    private static bool IsAmount(decimal amount, string currency)
    {
        if (amount is <= 0m or >= AmountCeiling)
        {
            return false;
        }

        return IsInMinorUnits(amount, currency);
    }

    private static bool IsInMinorUnits(decimal amount, string currency)
    {
        decimal minor = amount;

        for (int place = MinorUnitsOf(currency); place > 0; place--)
        {
            minor *= 10m;
        }

        return minor == decimal.Truncate(minor) && minor <= long.MaxValue;
    }

    /// <summary><c>RefundPaymentRules.AreLines</c>: none, or each line once and together within the refund.</summary>
    private static bool AreLines(IReadOnlyList<Line?>? lines, decimal amount, string currency) =>
        lines is null ||
        (lines.Count <= MaxLines &&
            lines.All(l => IsLine(l, currency)) &&
            lines.Select(l => l!.LineId).Distinct().Count() == lines.Count &&
            lines.Sum(l => l!.Amount) <= amount);

    private static bool IsLine(Line? line, string currency) =>
        line is not null &&
        line.LineId != Guid.Empty &&
        line.Quantity is > 0m and < AmountCeiling &&
        decimal.Round(line.Quantity, MaxQuantityPlaces) == line.Quantity &&
        line.Amount is >= 0m and < AmountCeiling &&
        IsInMinorUnits(line.Amount, currency);

    private static int MinorUnitsOf(string currency)
    {
        foreach ((int places, string[] codes) in MinorUnits)
        {
            if (codes.Contains(currency, StringComparer.Ordinal))
            {
                return places;
            }
        }

        return DefaultMinorUnits;
    }

    /// <summary><c>VisibleText.Holds</c>: bounded, not blank, and printable, read per code point.</summary>
    private static bool IsReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxReasonLength)
        {
            return false;
        }

        for (int i = 0; i < reason.Length; i++)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(reason, i) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned)
            {
                return false;
            }

            if (char.IsHighSurrogate(reason[i]))
            {
                i++;
            }
        }

        return true;
    }

    /// <summary><c>RefundPaymentRequest</c>.</summary>
    private sealed record Body(
        Guid RefundId,
        decimal Amount,
        string? Currency,
        string? Reason,
        IReadOnlyList<Line?>? Lines = null,
        int Sequence = 0);

    /// <summary><c>RefundLine</c>.</summary>
    private sealed record Line(Guid LineId, decimal Quantity, decimal Amount);
}
