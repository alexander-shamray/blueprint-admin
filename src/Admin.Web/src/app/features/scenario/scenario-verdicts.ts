import { MailListView, ReviewFlagView } from '../../core/host/host-types';
import { CarrierOutcome, WatchKey } from './scenario-run';

/** What run-locally.md ("After despatch there is nothing to compensate") observed a cancel after despatch answer. */
export const ALREADY_SHIPPED = { status: 422, code: 'order.already_shipped' } as const;

/** One request the carrier simulator logged, read from a WireMock.Net entry. */
export interface CarrierEntry {
  /** When the simulator received it, in ms since the epoch (`Request.DateTime`, UTC). */
  at: number;
  method: string;
  path: string;
  status: number;
  /** The booking's own id, the same on every retry of one booking (`Request.Body.shipmentId`), where the request has a body. */
  shipmentId: string | null;
}

/**
 * The entries of the simulator's `find` answer, or null for a body that is not an array of them (an error the simulator
 * sent, or a log cut short by the proxy's cap), so a malformed answer fails the step instead of reading as an empty log.
 */
export function carrierEntries(body: string): CarrierEntry[] | null {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return null;
  }
  if (!Array.isArray(parsed)) return null;
  const entries: CarrierEntry[] = [];
  for (const raw of parsed as unknown[]) {
    const entry = raw as { Request?: Record<string, unknown>; Response?: Record<string, unknown> } | null;
    const at = Date.parse(String(entry?.Request?.['DateTime']));
    const status = entry?.Response?.['StatusCode'];
    if (!entry?.Request || Number.isNaN(at) || typeof status !== 'number') return null;
    let shipmentId: string | null = null;
    const requestBody = entry.Request['Body'];
    if (typeof requestBody === 'string') {
      try {
        const id = (JSON.parse(requestBody) as { shipmentId?: unknown } | null)?.shipmentId;
        shipmentId = typeof id === 'string' ? id : null;
      } catch {
        shipmentId = null;
      }
    }
    entries.push({
      at,
      method: String(entry.Request['Method'] ?? ''),
      path: String(entry.Request['Path'] ?? ''),
      status,
      shipmentId,
    });
  }
  return entries;
}

/**
 * Every message Notifications sends and the event it answers, as `<template key>=<event>`: blueprint-backend
 * `Notifications.Application.Rendering.TemplateKeys` for the keys and the `Intake/<event>Handler` that records each. The key is
 * what a sent message's `Message-ID` carries after the event's id (`MailMessageId`).
 */
const MAIL_EVENTS = [
  'order-placed=OrderPlaced',
  'order-confirmed=OrderConfirmed',
  'order-amendment-proposed=OrderAmendmentProposed',
  'order-price-proposed=OrderPriceProposed',
  'order-price-lowered=OrderRepriced',
  'order-packed=OrderPacked',
  'order-cancelled=OrderCancelled',
  'payment-declined=PaymentDeclined',
  'payment-refunded=PaymentRefunded',
  'shipment-dispatched=ShipmentDispatched',
  'shipment-delivered=ShipmentDelivered',
  'receipt-issued=ReceiptIssued',
  'running-out=RegularPurchasesRunningOut',
];

/** The event a template's message answers, or the key itself for one this console does not know. */
export function mailEvent(template: string): string {
  const found = MAIL_EVENTS.find((e) => e.startsWith(`${template}=`));
  return found ? found.slice(template.length + 1) : template;
}

/** The mail a run sent: one entry for each event the sink holds a message for, with how many messages answered it. */
export interface MailTally {
  event: string;
  template: string;
  /** The event's id as the `Message-ID` spells it. */
  eventId: string;
  messages: number;
}

/**
 * The order's messages in the sink, counted by the event each answers, oldest first. Notifications stamps
 * `X-Correlation-Id` with the order's id, never the id the console sent, and derives the `Message-ID` from the event's
 * id, as `<event id>.<template key>@<domain>`, so a redelivery that sends twice sends the same id twice.
 */
export function tallyMail(view: MailListView, orderId: string): MailTally[] {
  const wanted = orderId.toLowerCase();
  const tallies = new Map<string, MailTally>();
  // The sink lists newest first; the count is told oldest first, the order the events happened in.
  for (const m of [...view.messages].reverse()) {
    if (m.correlationId?.toLowerCase() !== wanted) continue;
    // A `Message-ID` of another shape is counted under its whole id.
    const local = m.messageId.split('@')[0];
    const dot = local.indexOf('.');
    const eventId = dot < 0 ? local : local.slice(0, dot);
    const template = dot < 0 ? '' : local.slice(dot + 1);
    const key = `${eventId}.${template}`;
    const seen = tallies.get(key);
    if (seen) seen.messages++;
    else tallies.set(key, { event: mailEvent(template), template, eventId, messages: 1 });
  }
  return [...tallies.values()];
}

/** What one read shows of a step that polls: what it waits for, not yet, or a reason that waiting cannot change. */
export type PollVerdict =
  { kind: 'reached'; detail: string } | { kind: 'waiting'; detail: string } | { kind: 'failed'; reason: string };

/**
 * Whether the sink holds exactly one message for each event the script expects. A second for one event is the defect
 * the step exists to show, so it fails at once, as an unexpected event and an unreadable sink do. A missing one is
 * waited out, since the send worker is asynchronous. A wait and a pass say so when the sink listed only its newest.
 */
export function mailVerdict(view: MailListView, orderId: string, expected: readonly string[]): PollVerdict {
  if (!view.reachable) {
    return {
      kind: 'failed',
      reason: $localize`The mail sink could not be read: ${view.error ?? $localize`no reason given`}:error:.`,
    };
  }

  const tallies = tallyMail(view, orderId);
  const counts = tallies.map((t) => `${t.event} (${t.template}) ×${t.messages}`);
  const said = counts.length === 0 ? $localize`no message for this run yet` : counts.join(', ');
  const listed = view.messages.length;
  const cut =
    view.total > listed
      ? ' ' +
        $localize`The sink lists its newest ${listed}:listed: messages of ${view.total}:total:, so an older one is not counted.`
      : '';

  const doubled = tallies.filter((t) => t.messages > 1);
  if (doubled.length > 0) {
    const list = doubled
      .map((t) => $localize`${t.event}:event: (${t.template}:template:) sent ${t.messages}:count: times`)
      .join(', ');
    return {
      kind: 'failed',
      reason: $localize`A message was sent more than once: ${list}:list:. Counted: ${said}:said:.`,
    };
  }

  const unexpected = tallies.filter((t) => !expected.includes(t.template));
  if (unexpected.length > 0) {
    const list = unexpected.map((t) => (t.template ? `${t.event} (${t.template})` : t.eventId)).join(', ');
    return {
      kind: 'failed',
      reason: $localize`A message answered an event this run does not expect: ${list}:list:. Counted: ${said}:said:.`,
    };
  }

  const missing = expected.filter((template) => !tallies.some((t) => t.template === template));
  if (missing.length > 0) {
    const list = missing.map((t) => `${mailEvent(t)} (${t})`).join(', ');
    return { kind: 'waiting', detail: $localize`Not sent yet: ${list}:list:. Counted: ${said}:said:.` + cut };
  }

  return { kind: 'reached', detail: $localize`One message for each event the order raised: ${said}:said:.` + cut };
}

/**
 * Whether Ordering has logged the order as flagged for review for `reason` (run-locally.md, the Loki query). An order
 * may be flagged more than once, so another reason is said and waited past; only a Loki that could not be asked fails
 * the step. `placedAt` (ms, 0 when unknown) only says how long after the place it was logged.
 */
export function reviewVerdict(view: ReviewFlagView, reason: string, placedAt: number): PollVerdict {
  if (!view.reachable) {
    return {
      kind: 'failed',
      reason: $localize`Loki could not be read: ${view.error ?? $localize`no reason given`}:error:.`,
    };
  }

  // The host asked Loki by the order's own id, so every flag is this order's.
  const wanted = view.flags.find((f) => f.reason === reason);
  if (wanted) {
    const after = placedAt > 0 ? secondsBetween(new Date(placedAt).toISOString(), wanted.at) : null;
    return {
      kind: 'reached',
      detail:
        after === null
          ? $localize`Ordering logged "${wanted.line}:line:" at ${wanted.at}:at:.`
          : $localize`Ordering logged "${wanted.line}:line:" at ${wanted.at}:at:, ${after}:seconds: s after the order was placed.`,
    };
  }

  if (view.flags.length === 0) {
    return { kind: 'waiting', detail: $localize`Ordering has not logged this order as flagged for review yet.` };
  }

  const others = [...new Set(view.flags.map((f) => f.reason))].join(', ');
  return {
    kind: 'waiting',
    detail: $localize`Ordering has flagged it for review as ${others}:others:, not ${reason}:reason:; still waiting for ${reason}:reason:.`,
  };
}

/**
 * Whether Inventory holds the stock for the order (run-locally.md: the reservation read, `status: Reserved`). A 404 is
 * no reservation yet and another status is one not yet done with or already past it, both waited out until the cap.
 * Any other answer ends the step as the platform gave it, since waiting cannot change it.
 */
export function reservationVerdict(status: number, body: string): PollVerdict {
  if (status === 404) {
    return {
      kind: 'waiting',
      detail: $localize`Inventory answered 404: it has made no reservation for the order yet.`,
    };
  }
  if (status !== 200) return { kind: 'failed', reason: $localize`Answered ${status}:status:.` };

  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    parsed = null;
  }
  const seen =
    parsed && typeof parsed === 'object' && !Array.isArray(parsed)
      ? (parsed as Record<string, unknown>)['status']
      : undefined;
  if (typeof seen !== 'string') {
    return { kind: 'failed', reason: $localize`Answered 200, but not with a reservation the step can follow.` };
  }
  if (seen === 'Reserved') {
    return {
      kind: 'reached',
      detail: $localize`The reservation reads Reserved: Inventory holds the stock for the order.`,
    };
  }
  return { kind: 'waiting', detail: $localize`Last read: the reservation is ${seen}:state:, not Reserved yet.` };
}

/**
 * What the simulator's log must show of an order placed since `since` (ms), by the outcome its code scripts
 * (run-locally.md). The order's own booking is the first logged since then, and its retries share its `shipmentId`.
 * A booking carries no order id: only the filter's marker tells apart another run's order to the same code at that time.
 */
export function carrierVerdict(
  outcome: CarrierOutcome,
  bookings: readonly CarrierEntry[],
  polls: readonly CarrierEntry[],
  since: number,
): PollVerdict {
  const mine = bookings.filter((b) => b.at >= since).sort((a, b) => a.at - b.at);
  if (mine.length === 0) {
    return { kind: 'waiting', detail: $localize`The carrier has not been asked to book this order yet.` };
  }

  const first = mine[0];
  const attempts = first.shipmentId === null ? [first] : mine.filter((b) => b.shipmentId === first.shipmentId);
  const wrong = attempts.find((a) => a.status !== EXPECTED_STATUS[outcome]);
  if (wrong) {
    return {
      kind: 'failed',
      reason: $localize`The carrier answered ${wrong.status}:status: to a booking attempt, not ${EXPECTED_STATUS[outcome]}:expected:.`,
    };
  }

  const count = attempts.length;
  switch (outcome) {
    case 'refused':
      return { kind: 'reached', detail: $localize`The carrier refused the booking with 422.` };
    case 'down':
    case 'slow': {
      const down = outcome === 'down';
      if (count >= 2) {
        return {
          kind: 'reached',
          detail: down
            ? $localize`The carrier saw ${count}:count: attempts at the same booking, each answered 503.`
            : $localize`The carrier saw ${count}:count: attempts at the same booking, each answered 201 after Shipping had stopped waiting.`,
        };
      }
      return {
        kind: 'waiting',
        detail: down
          ? $localize`The carrier has seen one attempt, answered 503; Shipping backs off before it tries again.`
          : $localize`The carrier has seen one attempt, answered 201 after Shipping had stopped waiting; Shipping backs off before it tries again.`,
      };
    }
    default: {
      const after = polls.filter((p) => p.at > first.at).length;
      return after >= 2
        ? {
            kind: 'reached',
            detail: $localize`The carrier booked the parcel once (201) and its feed has been polled ${after}:polls:× since.`,
          }
        : {
            kind: 'waiting',
            detail: $localize`The carrier booked the parcel (201); its feed has been polled ${after}:polls:× since.`,
          };
    }
  }
}

/** The status each outcome's bookings are answered with (run-locally.md's carrier log). */
const EXPECTED_STATUS: Record<CarrierOutcome, number> = {
  refused: 422,
  down: 503,
  slow: 201,
  strange: 201,
};

/** Whether a refused cancel's body is the platform's `order.already_shipped` problem (a `code` member). */
export function isAlreadyShipped(status: number, body: string): boolean {
  return isProblem(ALREADY_SHIPPED, status, body);
}

/** What a claim of an order that is not waiting to be packed is refused with (blueprint-backend `OrderErrors.NotClaimable`). */
const NOT_CLAIMABLE = { status: 422, code: 'order.not_claimable' };

export function isNotClaimable(status: number, body: string): boolean {
  return isProblem(NOT_CLAIMABLE, status, body);
}

function isProblem(problem: { status: number; code: string }, status: number, body: string): boolean {
  if (status !== problem.status) return false;
  try {
    const parsed: unknown = JSON.parse(body);
    return !!parsed && typeof parsed === 'object' && (parsed as Record<string, unknown>)['code'] === problem.code;
  } catch {
    return false;
  }
}

/**
 * The cancellation outcomes an order can end in, as the BFF's order read spells them: blueprint-backend
 * `Web.Bff.Persistence.CancelOutcomes`, which `BuyerStatuses` takes its last three members from.
 */
export const CANCELLATIONS: readonly string[] = ['cancelled', 'out_of_stock', 'declined'];

/** The steps the order read's `timeline` keys, as blueprint-backend `Web.Bff.Orders.OrderTimeline` names them. */
export type TimelineStep = 'placed' | 'confirmed' | 'dispatched' | 'delivered' | 'cancelled';

/** What a watch reads from the BFF's `OrderDetail`; the rest of the body is shown, not read. */
export interface OrderRead {
  status: string;
  timeline: Record<TimelineStep, string | null>;
  asOf: string;
}

export const TIMELINE_STEPS: readonly TimelineStep[] = ['placed', 'confirmed', 'dispatched', 'delivered', 'cancelled'];

/** The order read's answer, or null for a body that is not one, so a malformed answer fails its step. */
export function orderRead(body: string): OrderRead | null {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return null;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return null;
  const o = parsed as Record<string, unknown>;
  const t = o['timeline'];
  if (typeof o['status'] !== 'string' || typeof o['asOf'] !== 'string') return null;
  if (!t || typeof t !== 'object' || Array.isArray(t)) return null;
  const timeline = {} as Record<TimelineStep, string | null>;
  for (const step of TIMELINE_STEPS) {
    const at = (t as Record<string, unknown>)[step];
    if (at !== null && typeof at !== 'string') return null;
    timeline[step] = at ?? null;
  }
  return { status: o['status'], timeline, asOf: o['asOf'] };
}

export type WatchVerdict = { kind: 'reached'; at: string } | { kind: 'waiting' } | { kind: 'failed'; reason: string };

/**
 * Whether one read shows the step a watch waits for. A forward step is read from the timeline, so a read already past
 * it counts, and an order that ended in a cancellation first fails it rather than waiting out the cap. The cancellation
 * watch takes `cancelled` alone: another end is the saga's own reason, or a cancel that came too late.
 */
export function verdict(key: WatchKey, read: OrderRead): WatchVerdict {
  if (key === 'held') {
    // run-locally.md's carrier table: a refusal, an outage, a slow carrier and a strange feed each leave the order confirmed.
    // Not a wait: the order is read once the carrier has been seen, and it is confirmed and not despatched or it is not.
    return read.status === 'confirmed' && read.timeline.dispatched === null
      ? { kind: 'reached', at: read.timeline.confirmed ?? read.asOf }
      : {
          kind: 'failed',
          reason: $localize`The order reads ${read.status}:status:, not confirmed: this script's cause should leave it there.`,
        };
  }

  if (key === 'unchanged') {
    // Not a wait: the cancel was refused, so the order is still where the script left it, despatched and never cancelled.
    return read.status === 'dispatched' && read.timeline.cancelled === null
      ? { kind: 'reached', at: read.timeline.dispatched ?? read.asOf }
      : {
          kind: 'failed',
          reason: $localize`The order reads ${read.status}:status:, not dispatched: the refused cancel should have moved nothing.`,
        };
  }

  if (key === 'declined' || key === 'out_of_stock') {
    // The saga's own refusals: the status the BFF gives the cause is the only one that will do.
    if (read.status === key) {
      return { kind: 'reached', at: read.timeline.cancelled ?? read.asOf };
    }
    if (read.status === 'delivered' || CANCELLATIONS.includes(read.status)) {
      return { kind: 'failed', reason: $localize`The order ended ${read.status}:status:, not ${key}:wanted:.` };
    }
    return { kind: 'waiting' };
  }

  if (key === 'cancelled') {
    if (read.status === 'cancelled') {
      return { kind: 'reached', at: read.timeline.cancelled ?? read.asOf };
    }
    if (read.status === 'delivered') {
      return { kind: 'failed', reason: $localize`The order was delivered: the cancel came too late.` };
    }
    if (CANCELLATIONS.includes(read.status)) {
      return {
        kind: 'failed',
        reason: $localize`The order ended ${read.status}:status:: the saga cancelled it for a reason of its own.`,
      };
    }
    return { kind: 'waiting' };
  }

  const at = read.timeline[key];
  if (at) return { kind: 'reached', at };
  if (CANCELLATIONS.includes(read.status)) {
    return { kind: 'failed', reason: $localize`The order ended ${read.status}:status: before it was ${key}:wanted:.` };
  }
  return { kind: 'waiting' };
}

/** Seconds from one instant to another, to one decimal place, or null where either is unreadable. */
export function secondsBetween(from: string | null, to: string): number | null {
  if (!from) return null;
  const ms = Date.parse(to) - Date.parse(from);
  return Number.isFinite(ms) ? Math.round(ms / 100) / 10 : null;
}
