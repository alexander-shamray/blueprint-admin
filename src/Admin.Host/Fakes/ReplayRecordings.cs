namespace Admin.Host.Fakes;

/// <summary>
/// What the rebuild's commands printed on this workstation on 2026-10-15, with no order placed, for
/// <see cref="FakePlatformScripts"/> to replay. Lines naming the queues, or a publisher that sent nothing, are not
/// recorded: they are written as the tool at the backend pin words them.
/// </summary>
internal static class ReplayRecordings
{
    private const string Named =
        "bff-order-events and bff-packing-events and bff-amendment-events and bff-receipt-events";

    /// <summary><c>dotnet run --project tools/bff-replay</c>: every row in the window was already in the BFF's inbox.</summary>
    public const string Repair = $"""
        Catalog: none of ADR-051's events sent from its outbox window.
        Ordering: none of ADR-051's events sent from its outbox window.
        Payments: none of ADR-051's events sent from its outbox window.
        Shipping: none of ADR-051's events sent from its outbox window.
        Receipts: none of ADR-051's events sent from its outbox window.
        Skipped 24 event(s) the BFF's inbox had handled.
        Sent 0 event(s) to {Named}.
        """;

    /// <summary><c>dotnet run --project tools/bff-replay -- --reset</c>, with the BFF stopped: the inbox was emptied, so all 24 are sent.</summary>
    public const string Rebuild = $"""
        Reset: the order rows and the inbox rows of {Named} are deleted.
        Catalog: 24 event(s) sent, the oldest from 2026-10-15T05:46:30.8941429+00:00.
        Ordering: none of ADR-051's events sent from its outbox window.
        Payments: none of ADR-051's events sent from its outbox window.
        Shipping: none of ADR-051's events sent from its outbox window.
        Receipts: none of ADR-051's events sent from its outbox window.
          Common.Contracts.Catalog.V1.ProductPublished: 24
        Sent 24 event(s) to {Named}.
        """;

    /// <summary><c>docker compose … stop web-bff</c>.</summary>
    public const string StopBff = """
         Container commerce-web-bff-1 Stopping
         Container commerce-web-bff-1 Stopped
        """;

    /// <summary><c>docker compose … start web-bff</c>.</summary>
    public const string StartBff = """
         Container commerce-object-store-init-1 Exited
         Container commerce-keycloak-1 Healthy
         Container commerce-bff-migrator-1 Exited
         Container commerce-web-bff-1 Starting
         Container commerce-web-bff-1 Started
        """;
}
