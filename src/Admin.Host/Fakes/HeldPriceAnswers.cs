namespace Admin.Host.Fakes;

/// <summary>
/// FakeGrafana's answer to the two held-price queries, in the shape <c>/api/v1/query</c> answers in, for a recording
/// that has neither. Written by hand: no live deployment holding prices has been recorded.
/// </summary>
internal static class HeldPriceAnswers
{
    public static string For(string field) => field switch
    {
        nameof(Telemetry.GoldenSignals.PriceHoldOutcomes) =>
            """
            {"status":"success","data":{"resultType":"vector","result":[
            {"metric":{"outcome":"paid"},"value":[1,"14"]},
            {"metric":{"outcome":"extended"},"value":[1,"3"]},
            {"metric":{"outcome":"declined"},"value":[1,"1"]}]}}
            """,
        nameof(Telemetry.GoldenSignals.PriceAnswerP95) =>
            """{"status":"success","data":{"resultType":"vector","result":[{"metric":{},"value":[1,"42"]}]}}""",
        _ => throw new KeyNotFoundException($"No recorded or hand-written answer for {field}."),
    };
}
