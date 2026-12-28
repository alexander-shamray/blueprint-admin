namespace Admin.Host.Broker;

/// <summary>
/// One consumer queue: its name, the endpoint that consumes it, and the backend constant that names it. A manifest's
/// queue (adopter manifest design §4.2) carries its owner as <see cref="BackendSymbol"/> and the manifest service
/// that consumes it as <see cref="Service"/>, which is null on every platform row.
/// </summary>
public sealed record PlatformQueue(string Name, string Consumer, string BackendSymbol, string? Service = null);

/// <summary>
/// The platform's consumer queues, each copied from the blueprint-backend constant that names it. The drift
/// gate reads every one of those constants against this table and fails on a queue in either list that the
/// other lacks (tests/Admin.Host.Tests/Drift/QueueDriftTests.cs).
/// </summary>
public static class PlatformQueues
{
    /// <summary>The queue run-locally.md says to let drain before ordering a product just published.</summary>
    public const string Projection = "ordering-catalog-events";

    /// <summary>The queue the BFF reads its order events from.</summary>
    public const string BffProjection = "bff-order-events";

    /// <summary>The queue the BFF reads its packed orders from.</summary>
    public const string BffPackings = "bff-packing-events";

    /// <summary>The queue the BFF reads its amendment proposals from.</summary>
    public const string BffAmendments = "bff-amendment-events";

    /// <summary>The queue the BFF reads its issued receipts from.</summary>
    public const string BffReceipts = "bff-receipt-events";

    /// <summary>
    /// Every queue <c>tools/bff-replay</c> sends the BFF's order projection to, its <c>Replay.Queues</c>, whose depths
    /// a repair or rebuild watches fall to zero (run-locally.md).
    /// </summary>
    public static readonly IReadOnlyList<string> BffProjections =
        [BffProjection, BffPackings, BffAmendments, BffReceipts];

    public static readonly PlatformQueue[] Table =
    [
        new(
            Projection,
            "Ordering's price projection",
            "Ordering.Infrastructure.Messaging.DependencyInjection.CatalogEventsQueue"),
        new(
            "ordering-product-names",
            "Ordering's product names",
            "Ordering.Infrastructure.Messaging.DependencyInjection.ProductNamesQueue"),
        new(
            "ordering-product-identifiers",
            "Ordering's product barcodes",
            "Ordering.Infrastructure.Messaging.DependencyInjection.ProductIdentifiersQueue"),
        new(
            "ordering-commands",
            "Ordering's command consumers",
            "Ordering.Infrastructure.Messaging.DependencyInjection.CommandsQueue"),
        new(
            "ordering-picking-commands",
            "Ordering's picking commands",
            "Ordering.Infrastructure.Messaging.DependencyInjection.PickingCommandsQueue"),
        new(
            "ordering-fulfilment-saga",
            "the fulfilment saga",
            "Ordering.Infrastructure.Messaging.DependencyInjection.FulfilmentSagaQueue"),
        new(
            "ordering-stock-events",
            "Ordering's stock projection",
            "Ordering.Infrastructure.Messaging.DependencyInjection.StockEventsQueue"),
        new(
            "ordering-proposal-timers",
            "Ordering's proposal expiry",
            "Ordering.Infrastructure.Messaging.DependencyInjection.ProposalTimersQueue"),
        new(
            "ordering-supplement-events",
            "Ordering's supplement verdicts",
            "Ordering.Infrastructure.Messaging.DependencyInjection.SupplementsQueue"),
        new(
            "ordering-stock-moves",
            "Ordering's refused line moves",
            "Ordering.Infrastructure.Messaging.DependencyInjection.StockMovesQueue"),
        new(
            "ordering-payment-captures",
            "Ordering's payment captures",
            "Ordering.Infrastructure.Messaging.DependencyInjection.CapturesQueue"),
        new(
            "inventory-commands",
            "Inventory's reserve and release",
            "Inventory.Infrastructure.Messaging.DependencyInjection.CommandsQueue"),
        new(
            "inventory-events",
            "Inventory's order events",
            "Inventory.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(
            "payments-commands",
            "Payments' authorise and void",
            "Payments.Infrastructure.Messaging.DependencyInjection.CommandsQueue"),
        new(
            "payments-events",
            "Payments' order events",
            "Payments.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(
            "payments-amendment-events",
            "Payments' order amendments",
            "Payments.Infrastructure.Messaging.DependencyInjection.AmendmentsQueue"),
        new(
            "catalog-inventory-events",
            "Catalog's stock levels",
            "Catalog.Infrastructure.Messaging.StockLevelConsumer.Queue"),
        new(
            "shipping-events",
            "Shipping's despatch and cancel",
            "Shipping.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(
            "shipping-packing-events",
            "Shipping's packed orders",
            "Shipping.Infrastructure.Messaging.DependencyInjection.PackingQueue"),
        new(
            "receipts-events",
            "Receipts' order and payment events",
            "Receipts.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(
            "exchange-events",
            "Exchange's order events",
            "Exchange.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(BffProjection, "the BFF's order projection", "Web.Bff.Messaging.DependencyInjection.EventsQueue"),
        new("bff-product-names", "the BFF's product names", "Web.Bff.Messaging.DependencyInjection.ProductNamesQueue"),
        new(BffPackings, "the BFF's packed orders", "Web.Bff.Messaging.DependencyInjection.PackingsQueue"),
        new(BffAmendments, "the BFF's amendment proposals", "Web.Bff.Messaging.DependencyInjection.AmendmentsQueue"),
        new(BffReceipts, "the BFF's issued receipts", "Web.Bff.Messaging.DependencyInjection.ReceiptsQueue"),
        new(
            "notifications-events",
            "Notifications' order and shipment events",
            "Notifications.Infrastructure.Messaging.DependencyInjection.EventsQueue"),
        new(
            "notifications-amendment-events",
            "Notifications' amendment proposals",
            "Notifications.Infrastructure.Messaging.DependencyInjection.AmendmentsQueue"),
        new(
            "notifications-reminder-events",
            "Notifications' running-out reminders",
            "Notifications.Infrastructure.Messaging.DependencyInjection.RemindersQueue"),
        new(
            "notifications-receipt-events",
            "Notifications' issued receipts",
            "Notifications.Infrastructure.Messaging.DependencyInjection.ReceiptsQueue"),
        new(
            "privacy-completions",
            "Privacy's completions from every holder",
            "Privacy.Infrastructure.Messaging.DependencyInjection.CompletionsQueue"),
        new(
            "ordering-privacy",
            "Ordering's erasure request",
            "Ordering.Infrastructure.Messaging.DependencyInjection.PrivacyQueue"),
        new(
            "payments-privacy",
            "Payments' erasure request",
            "Payments.Infrastructure.Messaging.DependencyInjection.PrivacyQueue"),
        new(
            "shipping-privacy",
            "Shipping's erasure request",
            "Shipping.Infrastructure.Messaging.DependencyInjection.PrivacyQueue"),
        new(
            "notifications-privacy",
            "Notifications' erasure request",
            "Notifications.Infrastructure.Messaging.DependencyInjection.PrivacyQueue"),
        new("bff-privacy", "the BFF's erasure request", "Web.Bff.Messaging.DependencyInjection.PrivacyQueue"),
        new(
            "receipts-privacy",
            "Receipts' erasure request",
            "Receipts.Infrastructure.Messaging.DependencyInjection.PrivacyQueue"),
    ];
}
