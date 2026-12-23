import { ApiCatalogView, ApiOperation } from '../../core/host/host-types';
import { PUBLISH_OPERATION } from '../api/api-client';

/**
 * Every step a script can take: run-locally.md's calls, in the order that document gives them, and
 * the watches that read the order back through the BFF's order read until it shows a step.
 */
export type StepKey =
  | 'upload'
  | 'publish'
  | 'thumbnail'
  | 'drain'
  | 'quote'
  | 'stock'
  | 'order'
  | 'lease'
  | 'restore'
  | 'cancel'
  | 'late_cancel'
  | 'confirmed'
  | 'pack'
  | 'dispatched'
  | 'delivered'
  | 'cancelled'
  | 'declined'
  | 'out_of_stock'
  | 'unchanged'
  | 'carrier'
  | 'flagged'
  | 'reserved'
  | 'stop'
  | 'held'
  | 'mail';

/** The steps that wait on the order read rather than send once. */
export type WatchKey = Extract<
  StepKey,
  'confirmed' | 'dispatched' | 'delivered' | 'cancelled' | 'declined' | 'out_of_stock' | 'unchanged' | 'held'
>;

const WATCHES: readonly StepKey[] = [
  'confirmed',
  'dispatched',
  'delivered',
  'cancelled',
  'declined',
  'out_of_stock',
  'unchanged',
  'held',
];

export function isWatch(key: StepKey): key is WatchKey {
  return WATCHES.includes(key);
}

export type ScriptKey =
  | 'deliver'
  | 'cancel'
  | 'declined'
  | 'out-of-stock'
  | 'in-transit'
  | 'already-shipped'
  | 'stock-timeout'
  | 'payment-timeout'
  | 'despatch-timeout'
  | 'release-timeout'
  | 'carrier-refused'
  | 'carrier-down'
  | 'carrier-slow'
  | 'carrier-strange'
  | 'image';

/** What the carrier simulator's request log shows of each code the order read cannot tell apart (run-locally.md, the carrier log). */
export type CarrierOutcome = 'refused' | 'down' | 'slow' | 'strange';

/** The review Ordering raises when a wait of the saga lapses (blueprint-backend `OrderReviews`), by the reason it records. */
export interface ScriptReview {
  reason: string;
}

/** The code an order is placed to and what the simulator's log must then show of it. */
export interface ScriptCarrier {
  code: string;
  outcome: CarrierOutcome;
}

/**
 * A change to the stack the script holds for its cause (spec §5.3, Scenario service control): the ids of
 * the host's `ScenarioControl.Table`, and how long the host holds them before it restores them itself. The `lease` step takes
 * it and the `restore` step ends it, which runs whatever happened between.
 */
export interface ScriptLease {
  changes: readonly string[];
  holdSeconds: number;
}

export interface Script {
  title: string;
  /** One sentence for the page, saying what the run does as run-locally.md does it by hand. */
  intro: string;
  steps: readonly StepKey[];
  /**
   * The cause of an unhappy branch, each one a paragraph of run-locally.md: the amount the product
   * is published at, and the stock set on hand before the order.
   */
  amount?: number;
  onHand?: number;
  /**
   * The delivery postal code the order is placed to, which scripts the carrier simulator (run-locally.md, "The carrier's
   * answer is scripted by the delivery postal code"). Unset, the example body's own code takes the default outcome.
   */
  postalCode?: string;
  /** The change to the stack its cause needs, taken by the `lease` step and always ended by the `restore` step. */
  lease?: ScriptLease;
  /** The carrier outcome its `carrier` step reads from the simulator's request log. */
  carrier?: ScriptCarrier;
  /** The reason Ordering must log when it flags the order for review, which its `flagged` step reads (run-locally.md, the Loki query). */
  review?: ScriptReview;
  /**
   * A `ScenarioControl.Table` id its `stop` step takes while the lease is held, after the steps before it: the cause needs the
   * stack as it was until then (the stock reserved first, then Inventory stopped), which a change taken with the lease cannot give.
   */
  lateChange?: string;
  /**
   * The template keys of the mail the run must have sent by its end, one message each (`MAIL_EVENTS` names the event each
   * answers), which its `mail` step counts in the mail sink.
   */
  mail?: readonly string[];
}

export const SCRIPT_KEYS: readonly ScriptKey[] = [
  'deliver',
  'cancel',
  'declined',
  'out-of-stock',
  'in-transit',
  'already-shipped',
  'stock-timeout',
  'payment-timeout',
  'despatch-timeout',
  'release-timeout',
  'carrier-refused',
  'carrier-down',
  'carrier-slow',
  'carrier-strange',
  'image',
];

/** How the carrier step polls the simulator's log and how long it waits: Shipping backs off after a refusal, so a minute or two (run-locally.md). */
export const CARRIER_POLL_MS = 5000;
export const CARRIER_WATCH_MS = 240_000;

/**
 * How the flagged step reads Ordering's log line and how long it waits: the despatch wait is 60 s with the short-timeouts
 * override (`deploy/compose/docker-compose.short-timeouts.yml`) and Loki lags the log a few seconds behind it.
 */
export const REVIEW_POLL_MS = 5000;
export const REVIEW_WATCH_MS = 150_000;

/**
 * How the reserved step reads Inventory's reservation: the saga asks for it as soon as the order is placed, so a few seconds,
 * and a minute covers the projection and a slow start.
 */
export const RESERVATION_POLL_MS = 1000;
export const RESERVATION_WATCH_MS = 60_000;

/** run-locally.md's carrier table: the postal code each outcome is scripted by. */
const CARRIER_STEPS: readonly StepKey[] = [
  'publish',
  'drain',
  'stock',
  'quote',
  'order',
  'confirmed',
  'pack',
  'carrier',
  'held',
  'mail',
];

/** The host's `ScenarioControl` change ids (ids, not copies of what they do: the host's table owns that). */
const SHORT_WAITS = 'short-waits';
const STOP_INVENTORY = 'stop-inventory';

/**
 * run-locally.md, "The branches, then": a total ending .09 is the payment simulator answering after the adapter's own
 * budget, which holds Payments up, so the order is declined only by the saga's payment wait.
 */
const PAYMENT_WAIT_AMOUNT = 10.09;

/** run-locally.md's carrier table: `SIM-STRANGE` books the parcel and never has it collected, so the despatch wait lapses. */
const STRANGE_CODE = 'SIM-STRANGE';

/** run-locally.md's carrier table: `SIM-TRANSIT` is collected and never delivered, so the order read stays `dispatched`. */
const IN_TRANSIT_CODE = 'SIM-TRANSIT';

/** run-locally.md, "A declined payment is caused by the amount": a price ending `.01` is `card_declined`. */
const DECLINED_AMOUNT = 10.01;

/** run-locally.md's stock example, "Stock for a product, and setting it": enough for the order to reserve. */
const STOCKED = 10;

export const SCRIPTS: Record<ScriptKey, Script> = {
  deliver: {
    title: $localize`Order to delivered`,
    intro: $localize`Publish a product, wait for ordering-catalog-events to drain, set its stock on hand, quote a basket holding it, order it, pack it once it is confirmed, and read the order back until the platform has despatched and delivered it.`,
    steps: ['publish', 'drain', 'stock', 'quote', 'order', 'confirmed', 'pack', 'dispatched', 'delivered', 'mail'],
    onHand: STOCKED,
    // Payments captures at the despatch, and a packed order whose money is taken owes a receipt (backend ADR-354, ADR-366).
    mail: ['order-placed', 'order-confirmed', 'shipment-dispatched', 'receipt-issued', 'shipment-delivered'],
  },
  cancel: {
    title: $localize`Order and cancel`,
    intro: $localize`Publish a product, wait for ordering-catalog-events to drain, set its stock on hand, quote a basket holding it, order it, cancel the order, and read it back until the platform says it is cancelled.`,
    steps: ['publish', 'drain', 'stock', 'quote', 'order', 'cancel', 'cancelled', 'mail'],
    onHand: STOCKED,
    // The cancel is asked a fraction of a second after the place, long before the saga confirms: no confirmation is mailed.
    mail: ['order-placed', 'order-cancelled'],
  },
  declined: {
    title: $localize`Payment declined`,
    intro: $localize`Publish a product at 10.01, because the payment simulator declines an amount whose minor units are .01, stock it, order it, and read the order back until the saga says it was declined.`,
    steps: ['publish', 'drain', 'stock', 'quote', 'order', 'declined', 'mail'],
    amount: DECLINED_AMOUNT,
    onHand: STOCKED,
    // The saga compensates a declined payment by cancelling the order, so Notifications mails both events.
    mail: ['order-placed', 'order-cancelled', 'payment-declined'],
  },
  // A script of its own, not two steps woven into the order scripts: the store is not the saga, and an order script
  // that failed on a broken store would hide the saga regression it exists to find.
  image: {
    title: $localize`Product with an image`,
    intro: $localize`Ask the BFF for a pre-signed upload, PUT an image to the object store, publish a product with the key it returned, read the product back, and fetch its thumbnail from image-edge as a buyer's browser would.`,
    steps: ['upload', 'publish', 'thumbnail'],
  },
  'out-of-stock': {
    title: $localize`Reservation failed`,
    intro: $localize`Publish a product, set its stock on hand to 0, order it, and read the order back until the saga says it is out of stock.`,
    steps: ['publish', 'drain', 'stock', 'quote', 'order', 'out_of_stock', 'mail'],
    onHand: 0,
    mail: ['order-placed', 'order-cancelled'],
  },
  'in-transit': {
    title: $localize`Parcel collected, never delivered`,
    intro: $localize`Publish a product, stock it, order it to the delivery postal code SIM-TRANSIT, which scripts the carrier simulator to collect the parcel and never deliver it, and read the order back until it is despatched. It stays despatched.`,
    steps: ['publish', 'drain', 'stock', 'quote', 'order', 'confirmed', 'pack', 'dispatched'],
    onHand: STOCKED,
    postalCode: IN_TRANSIT_CODE,
  },
  'already-shipped': {
    title: $localize`Cancel after despatch`,
    intro: $localize`Order a stocked product to SIM-TRANSIT, wait until the order is despatched, ask to cancel it, expect the platform to refuse with 422 order.already_shipped, and read the order back unchanged.`,
    steps: [
      'publish',
      'drain',
      'stock',
      'quote',
      'order',
      'confirmed',
      'pack',
      'dispatched',
      'late_cancel',
      'unchanged',
    ],
    onHand: STOCKED,
    postalCode: IN_TRANSIT_CODE,
  },
  'stock-timeout': {
    title: $localize`Stock timeout`,
    intro: $localize`Shorten the saga's waits and stop Inventory, so nothing can answer the reservation; publish a product, order it, and read the order back until the saga's own stock wait has lapsed and ended it out of stock. Only that wait can have ended it. The stack is restored afterwards, whatever happens.`,
    steps: ['lease', 'publish', 'drain', 'order', 'out_of_stock', 'mail', 'restore'],
    lease: { changes: [SHORT_WAITS, STOP_INVENTORY], holdSeconds: 420 },
    // Notifications is not Inventory: the cancel is mailed with Inventory stopped (read live, 2 of 2 runs).
    mail: ['order-placed', 'order-cancelled'],
  },
  'payment-timeout': {
    title: $localize`Payment timeout`,
    intro: $localize`Shorten the saga's waits, publish a product at 10.09 (the payment simulator answers a total ending .09 after the adapter's own budget), stock it, order it, and read the order back until the saga's payment wait has lapsed and declined it. A .09 order holds Payments up while it waits, so run nothing else beside it. The stack is restored afterwards, whatever happens.`,
    steps: ['lease', 'publish', 'drain', 'stock', 'quote', 'order', 'declined', 'mail', 'restore'],
    amount: PAYMENT_WAIT_AMOUNT,
    onHand: STOCKED,
    lease: { changes: [SHORT_WAITS], holdSeconds: 360 },
    // The saga compensates the lapsed payment wait as it does a declined payment (read live, 2 of 2 runs).
    mail: ['order-placed', 'order-cancelled', 'payment-declined'],
  },
  'despatch-timeout': {
    title: $localize`Despatch timeout`,
    intro: $localize`Shorten the saga's waits, publish a product, stock it, and order it to the delivery postal code SIM-STRANGE, whose parcel is booked and never collected; read Ordering's log until the despatch wait has lapsed and it has flagged the order for review as not_despatched, and read the order back still confirmed. Nothing compensates it: a person owns it now. The stack is restored afterwards, whatever happens.`,
    steps: [
      'lease',
      'publish',
      'drain',
      'stock',
      'quote',
      'order',
      'confirmed',
      'pack',
      'flagged',
      'held',
      'mail',
      'restore',
    ],
    onHand: STOCKED,
    postalCode: STRANGE_CODE,
    lease: { changes: [SHORT_WAITS], holdSeconds: 420 },
    review: { reason: 'not_despatched' },
    // A review flag mails nothing: the order stays confirmed (read live, 2 of 2 runs).
    mail: ['order-placed', 'order-confirmed'],
  },
  'release-timeout': {
    title: $localize`Release timeout`,
    intro: $localize`Shorten the saga's waits, publish a product at 10.09 (a total ending .09 holds the payment, so the stock is reserved and the order is not yet confirmed), stock it, order it, wait until Inventory has reserved the stock, stop Inventory, and cancel the order; read the order cancelled while the release the saga asks for is never answered, and Ordering's log until it has flagged the order for review as stock_not_released. A .09 order holds Payments up while it waits, so run nothing else beside it. The stack is restored afterwards, whatever happens.`,
    steps: [
      'lease',
      'publish',
      'drain',
      'stock',
      'quote',
      'order',
      'reserved',
      'stop',
      'cancel',
      'cancelled',
      'flagged',
      'mail',
      'restore',
    ],
    amount: PAYMENT_WAIT_AMOUNT,
    onHand: STOCKED,
    lease: { changes: [SHORT_WAITS], holdSeconds: 420 },
    lateChange: STOP_INVENTORY,
    review: { reason: 'stock_not_released' },
    // Cancelled before the held payment answered, so no confirmation (read live, 2 of 2 runs).
    mail: ['order-placed', 'order-cancelled'],
  },
  'carrier-refused': carrierScript(
    $localize`Carrier refuses the address`,
    'SIM-REFUSED',
    'refused',
    $localize`the carrier refuses the booking with 422 address_not_serviceable`,
  ),
  'carrier-down': carrierScript(
    $localize`Carrier is down`,
    'SIM-DOWN',
    'down',
    $localize`the carrier answers every booking attempt 503, and Shipping tries again`,
  ),
  'carrier-slow': carrierScript(
    $localize`Carrier is slow`,
    'SIM-SLOW',
    'slow',
    $localize`the carrier answers after Shipping has stopped waiting, so the same booking is tried again`,
  ),
  'carrier-strange': carrierScript(
    $localize`Carrier feed is strange`,
    STRANGE_CODE,
    'strange',
    $localize`the carrier books the parcel and then serves a feed Shipping refuses whole, so it is polled again and again`,
  ),
};

/**
 * One of the four carrier outcomes the order read cannot tell apart (run-locally.md's carrier table): the order is placed to
 * the code that scripts the simulator, and the simulator's own request log says what the carrier saw. The order read is then
 * held to what the document says it shows, a confirmed order. Only the carrier's side is asserted: the shipment's own state
 * (`Unfulfillable`, `Pending`, `Booked`) is in a table the console does not query.
 */
function carrierScript(title: string, code: string, outcome: CarrierOutcome, saw: string): Script {
  return {
    title,
    intro: $localize`Publish a product, stock it, order it to the delivery postal code ${code}:code:, and read the carrier simulator's request log until it shows ${saw}:saw:. The order read is then held to what run-locally.md says it shows: confirmed, never despatched. Only what the carrier saw is asserted, not the shipment's own state.`,
    steps: CARRIER_STEPS,
    onHand: STOCKED,
    postalCode: code,
    carrier: { code, outcome },
    // Confirmed and never despatched, whatever the carrier did: read live, 10 of 10 runs across the four outcomes.
    mail: ['order-placed', 'order-confirmed'],
  };
}

export const STEP_TITLES: Record<StepKey, string> = {
  upload: $localize`Upload a product image`,
  publish: $localize`Publish a product`,
  thumbnail: $localize`Read the image back through the edge`,
  drain: $localize`Wait for the projection`,
  quote: $localize`Quote a basket`,
  stock: $localize`Set the stock on hand`,
  order: $localize`Place an order`,
  cancel: $localize`Cancel it`,
  lease: $localize`Change the stack for the cause`,
  restore: $localize`Restore the stack`,
  late_cancel: $localize`Ask to cancel it after despatch`,
  confirmed: $localize`Wait for confirmed`,
  pack: $localize`Pack it`,
  dispatched: $localize`Wait for despatch`,
  delivered: $localize`Wait for delivery`,
  cancelled: $localize`Wait for the cancellation`,
  declined: $localize`Wait for the decline`,
  out_of_stock: $localize`Wait for the stock refusal`,
  unchanged: $localize`Read the order back unchanged`,
  carrier: $localize`Read what the carrier saw`,
  flagged: $localize`Read the review the platform raised`,
  reserved: $localize`Wait for the stock to be reserved`,
  stop: $localize`Stop Inventory now the stock is reserved`,
  held: $localize`Read the order back still confirmed`,
  mail: $localize`Count the mail the order sent`,
};

/**
 * What each watch is waiting for, said while it waits, because on an asynchronous platform "nothing
 * is happening" is the normal state for a while. Shipping books the carrier and reads its tracking on
 * timers of its own (blueprint-backend `CarrierHop.FulfilmentTick`, `CarrierHop.TrackingPollInterval`),
 * which is why the two Shipping steps wait in silence before they move.
 */
export const WATCHING_FOR: Record<WatchKey, string> = {
  confirmed: $localize`the fulfilment saga to reserve the stock, authorise the payment and confirm the order`,
  dispatched: $localize`Shipping to book the carrier for the packed order, which it does on a timer of its own`,
  delivered: $localize`Shipping's tracking to read the carrier's delivered event, which it polls on a timer`,
  cancelled: $localize`the saga to act on the cancel`,
  declined: $localize`the saga to ask the payment provider to authorise the order and be refused`,
  out_of_stock: $localize`the saga to ask Inventory to reserve the stock and be refused`,
  unchanged: $localize`the order read, which a refused cancel leaves where it was: despatched and no longer cancellable`,
  held: $localize`the order read, which a carrier that refused, was down or slow, or served a strange feed, and a despatch that never comes, leave at confirmed`,
};

/** The calls the steps make, each by its role. */
export type OperationRole =
  | 'image'
  | 'publish'
  | 'product'
  | 'stock'
  | 'quote'
  | 'order'
  | 'cancel'
  | 'claim'
  | 'pack'
  | 'read'
  | 'bookings'
  | 'polls'
  | 'reservation'
  | 'saga';

/**
 * The catalog operation each role sends, by the id the host gives it: `<source>:<operationId>` for
 * the OpenAPI ones (the backend's `WithName` in ProductEndpoints.cs and OrderEndpoints.cs) and the
 * curated BFF quote and order read (Admin.Host `CuratedOperations`). A body is that operation's
 * example, which `RunLocallyExamples` owns.
 */
export const SCENARIO_OPERATIONS: Record<OperationRole, string> = {
  image: 'bff:IssueProductImageUpload',
  publish: `catalog:${PUBLISH_OPERATION}`,
  product: 'catalog:GetProduct',
  stock: 'inventory:SetOnHand',
  quote: 'bff:Quote',
  order: 'ordering:PlaceOrder',
  cancel: 'ordering:CancelOrder',
  claim: 'ordering:ClaimOrder',
  pack: 'ordering:MarkOrderPacked',
  read: 'bff:GetOrder',
  bookings: 'carrier:FindBookings',
  polls: 'carrier:FindFeedPolls',
  reservation: 'inventory:GetReservation',
  // Beside the order read, not a step of its own: a catalog without it leaves the strip with the BFF's column alone.
  saga: 'ordering:GetOrderSagaState',
};

/** The role a step sends as; the drain asks the broker and sends none. */
export function roleOf(key: StepKey): OperationRole | null {
  if (key === 'drain' || key === 'lease' || key === 'restore' || key === 'flagged' || key === 'stop' || key === 'mail')
    return null;
  if (key === 'upload') return 'image';
  if (key === 'thumbnail') return 'product';
  if (key === 'late_cancel') return 'cancel';
  if (key === 'carrier') return 'bookings';
  if (key === 'reserved') return 'reservation';
  return isWatch(key) ? 'read' : key;
}

export type ScenarioOperations = Partial<Record<OperationRole, ApiOperation>>;

/**
 * Every operation the script needs, or the reasons it cannot start: one missing from the catalog,
 * or listed as unavailable because its service's document did not load.
 */
export function resolveOperations(
  view: ApiCatalogView,
  script: Script,
): { operations: ScenarioOperations | null; missing: string[] } {
  const roles = [...new Set(script.steps.map(roleOf).filter((r): r is OperationRole => r !== null))];
  // A strange feed is read by its polls as well as its bookings; no other step names the second filter.
  if (script.carrier?.outcome === 'strange') roles.push('polls');
  // Packing is two calls: the claim, then the packing under it.
  if (roles.includes('pack')) roles.push('claim');
  const found: ScenarioOperations = {};
  const missing: string[] = [];
  for (const role of roles) {
    const id = SCENARIO_OPERATIONS[role];
    const operation = view.operations.find((o) => o.id === id);
    if (!operation) {
      missing.push($localize`${id}:id: is not in the operation catalog`);
    } else if (!operation.available) {
      const error = view.sources.find((s) => s.name === operation.source)?.error;
      const reason = $localize`${id}:id: is unavailable: its service's document did not load`;
      missing.push(error ? $localize`${reason}:reason:: ${error}:error:` : reason);
    } else {
      found[role] = operation;
    }
  }
  // The saga's read is the second column of the strip, never a reason a script cannot run: an older backend lacks it.
  const saga = roles.includes('read') ? view.operations.find((o) => o.id === SCENARIO_OPERATIONS.saga) : undefined;
  if (saga?.available) found.saga = saga;
  return { operations: missing.length === 0 ? found : null, missing };
}

/**
 * One run's correlation id for one step, by a platform script's key or a manifest scenario's id (§4.7): letters, digits
 * and `-` only, well inside the 128 characters the backend adopts (`Common.Web.CorrelationIdExtensions`), so the id the
 * Trace screen is asked for is the one the platform logged.
 */
export function stepCorrelationId(run: string, key: string): string {
  return `scenario-${run}-${key}`;
}
