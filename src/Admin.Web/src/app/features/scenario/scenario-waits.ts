import { signal } from '@angular/core';
import { exhaustMap, firstValueFrom, lastValueFrom, takeUntil, takeWhile, tap, timeout, timer } from 'rxjs';
import {
  ApiOperation,
  Identity,
  MailListView,
  ManifestProcess,
  ProjectionDrain,
  ProxyResult,
  QueuesView,
  ReviewFlagView,
} from '../../core/host/host-types';
import { DRAIN_POLL_MS, DRAIN_WATCH_MS } from '../api/api-client';
import { buildUrl } from '../api/request-builder';
import { withCarrierCode, withFeedOrder } from './scenario-bodies';
import { ScenarioCalls, describe } from './scenario-calls';
import {
  CARRIER_POLL_MS,
  CARRIER_WATCH_MS,
  RESERVATION_POLL_MS,
  RESERVATION_WATCH_MS,
  REVIEW_POLL_MS,
  REVIEW_WATCH_MS,
  ScenarioOperations,
  Script,
  StepKey,
  WATCHING_FOR,
  WatchKey,
  stepCorrelationId,
} from './scenario-run';
import { ProcessRead, ProcessWord, processWord } from './scenario-processes';
import { SagaRead, SagaWord, sagaWord } from './scenario-saga';
import {
  CarrierEntry,
  carrierEntries,
  carrierVerdict,
  mailVerdict,
  orderRead,
  reservationVerdict,
  reviewVerdict,
  secondsBetween,
  verdict,
} from './scenario-verdicts';

/** The reads the strip keeps: a watch polls every few seconds for minutes, and the first and last are what it shows. */
const SAGA_READS_KEPT = 200;

/** The steps that read until the platform shows what they wait for, and what those reads leave for the later ones. */
export class ScenarioWaits {
  /** When this run's order was placed, in ms, as the order read gave it: where the carrier step starts reading the simulator's log. */
  private placedAt = 0;

  /** The mark this run put in its order's address, so the carrier step reads this run's bookings and not the whole journal's. */
  carrierMarker = '';

  /**
   * Whether the BFF has answered for this run's order yet, across its watches: once it has, a 404 is the BFF
   * losing an order it held, not one it has still to learn of, and ends the step.
   */
  private orderAnswered = false;

  readonly projection = signal<ProjectionDrain | null>(null);

  /** Every order read the run's watches made, oldest first and capped; the strip is computed from them (spec §5.13). */
  readonly sagaReads = signal<SagaRead[]>([]);
  /** The broker's queues as the drain step first read them, kept for the export's depths. */
  queuesBefore: QueuesView | null = null;
  /** The manifest's processes keyed by the run's order, each read beside the saga's at every order read (§6.1). */
  processes: readonly ManifestProcess[] = [];

  constructor(private readonly calls: ScenarioCalls) {}

  /** A new run: nothing read yet. */
  begin(): void {
    this.orderAnswered = false;
    this.placedAt = 0;
    this.carrierMarker = '';
    this.projection.set(null);
    this.sagaReads.set([]);
    this.queuesBefore = null;
  }

  /**
   * run-locally.md: Ordering prices from its projection, so an order for a product just published waits until
   * ordering-catalog-events drains. Polled as the API screen's drain watch is, with its interval and cap; anything
   * short of drained ends the run rather than ordering against a projection that may not hold the price.
   */
  async drain(): Promise<boolean> {
    // `stopped` does not replay, so a Cancel while the publish was out is checked here.
    if (this.calls.cancelled) return false;
    this.calls.patch('drain', { state: 'running', detail: $localize`Polling the broker.` });

    let last: QueuesView | undefined;
    try {
      last = await lastValueFrom(
        timer(0, DRAIN_POLL_MS).pipe(
          exhaustMap(() => this.calls.host.brokerQueues()),
          tap((view) => {
            this.queuesBefore ??= view;
            this.projection.set(view.reachable ? view.projection : null);
          }),
          takeWhile((view) => view.reachable && view.projection.found && !view.projection.drained, true),
          takeUntil(timer(DRAIN_WATCH_MS)),
          takeUntil(this.calls.stopped),
        ),
        { defaultValue: undefined },
      );
    } catch (e: unknown) {
      // The last snapshot would otherwise sit beside the failure as though it were current.
      this.projection.set(null);
      if (!this.calls.cancelled) this.calls.patch('drain', { state: 'failed', detail: describe(e) });
      return false;
    }

    if (this.calls.cancelled) return false;
    if (!last) {
      this.calls.patch('drain', {
        state: 'failed',
        detail: $localize`The broker did not answer before the wait ran out.`,
      });
      return false;
    }
    if (!last.reachable) {
      this.calls.patch('drain', {
        state: 'failed',
        detail: $localize`The broker did not answer: ${last.error ?? $localize`no reason given`}:error:.`,
      });
      return false;
    }

    const p = last.projection;
    if (!p.found) {
      this.calls.patch('drain', {
        state: 'failed',
        detail: $localize`${p.queue}:queue: is not declared: Ordering has not started, so it cannot price an order.`,
      });
      return false;
    }
    if (!p.drained) {
      this.calls.patch('drain', {
        state: 'failed',
        detail:
          p.messages == null
            ? $localize`${p.queue}:queue: still holds messages after ${DRAIN_WATCH_MS / 1000}:cap: s; the Broker screen shows where they are.`
            : $localize`${p.queue}:queue: still holds messages after ${DRAIN_WATCH_MS / 1000}:cap: s (${p.messages}:count: of them); the Broker screen shows where they are.`,
      });
      return false;
    }

    // Necessary, not sufficient: the backend's OutboxDispatcher sends the event later, so an empty queue can precede it.
    // Nothing the platform exposes says one product is projected, so a place-order that still finds no price answers as
    // the platform does. A product-specific signal is a blueprint-backend change.
    this.calls.patch('drain', {
      state: 'ok',
      detail: $localize`${p.queue}:queue: is empty, which is what run-locally.md waits for before ordering.`,
    });
    return true;
  }

  /**
   * Reads the order through the BFF until it shows the step `key` waits for, with the drain's interval and cap. A 404
   * before the first answer is the BFF not having projected the order yet, and is waited out; any other status ends
   * the step as the platform answered it, a 401 included, and is never retried.
   */
  async watch(
    key: WatchKey,
    read: ApiOperation,
    run: string,
    identity: Identity,
    orderId: string,
    sagaRead?: ApiOperation,
  ): Promise<boolean> {
    if (this.calls.cancelled) return false;

    const correlationId = stepCorrelationId(run, key);
    const url = buildUrl(read.url, { [read.pathParameters[0]?.name ?? 'id']: orderId }, {});
    const waiting = $localize`Waiting for ${WATCHING_FOR[key]}:what:: reading the order every ${DRAIN_POLL_MS / 1000}:poll: s for up to ${DRAIN_WATCH_MS / 1000}:cap: s.`;
    this.calls.patch(key, { state: 'running', correlationId, request: `${read.method} ${url}`, detail: waiting });

    const deadline = Date.now() + DRAIN_WATCH_MS;
    let last: string;
    let sentUnderId = false;

    for (;;) {
      const result = await this.calls.exchange(key, read.method, url, '', identity, correlationId, sentUnderId);
      // A Cancel while the read was in flight ends the step without another wait.
      if (result === null || this.calls.cancelled) return false;
      sentUnderId = true;

      if (result.status === 404 && !this.orderAnswered) {
        last = $localize`The BFF answered 404: it has not learned of the order yet.`;
        this.calls.patch(key, { status: result.status, body: result.body });
      } else if (result.status !== 200) {
        this.calls.patch(key, {
          state: 'failed',
          status: result.status,
          body: result.body,
          detail: $localize`Answered ${result.status}:status:.`,
        });
        return false;
      } else {
        this.orderAnswered = true;
        const order = orderRead(result.body);
        // The carrier step reads the simulator's log from when this order was placed, by the platform's own clock.
        const placed = order?.timeline.placed ? Date.parse(order.timeline.placed) : Number.NaN;
        if (!Number.isNaN(placed)) this.placedAt = placed;
        if (order === null) {
          this.calls.patch(key, {
            state: 'failed',
            status: result.status,
            body: result.body,
            detail: $localize`Answered 200, but not with an order read the watch can follow.`,
          });
          return false;
        }

        const readAt = Date.now();
        const [saga, processes] = await Promise.all([
          this.readSaga(sagaRead, orderId, identity, correlationId),
          Promise.all(this.processes.map((p) => this.readProcess(p, orderId, identity, correlationId))),
        ]);
        this.keepRead({ readAt, status: order.status, asOf: order.asOf, timeline: order.timeline, saga, processes });
        if (this.calls.cancelled) return false;

        const v = verdict(key, order);
        if (v.kind === 'reached') {
          const after = secondsBetween(order.timeline.placed, v.at);
          this.calls.patch(key, {
            state: 'ok',
            status: result.status,
            body: result.body,
            detail:
              after === null
                ? $localize`The order read shows ${key}:status: at ${v.at}:at:.`
                : $localize`The order read shows ${key}:status: at ${v.at}:at:, ${after}:seconds: s after it was placed.`,
          });
          return true;
        }
        if (v.kind === 'failed') {
          this.calls.patch(key, { state: 'failed', status: result.status, body: result.body, detail: v.reason });
          return false;
        }
        last = $localize`Last read: ${order.status}:status:, as the BFF knew it at ${order.asOf}:asOf:.`;
        this.calls.patch(key, { status: result.status, body: result.body });
      }

      if (Date.now() >= deadline) {
        this.calls.patch(key, {
          state: 'failed',
          detail: $localize`Not ${key}:status: after ${DRAIN_WATCH_MS / 1000}:cap: s. ${last}:last:`,
        });
        return false;
      }
      this.calls.patch(key, { detail: `${waiting} ${last}` });

      await firstValueFrom(timer(DRAIN_POLL_MS).pipe(takeUntil(this.calls.stopped)), {
        defaultValue: undefined,
      });
      if (this.calls.cancelled) return false;
    }
  }

  /** One order read for the strip, the oldest dropped past the cap. */
  keepRead(read: SagaRead): void {
    this.sagaReads.update((all) => [...all.slice(-(SAGA_READS_KEPT - 1)), read]);
  }

  /**
   * The saga's own word on the order, read straight after the BFF's so the strip can set the two side by side. It
   * belongs to no step: a read that fails, or is unanswered after a poll interval, leaves no mark on one, and the strip
   * says so instead. Null where the catalog has no such read. A token the proxy refused is unreadable too.
   */
  async readSaga(
    read: ApiOperation | undefined,
    orderId: string,
    identity: Identity,
    correlationId: string,
  ): Promise<SagaWord | null> {
    if (!read || this.calls.cancelled) return null;

    const url = buildUrl(read.url, { [read.pathParameters[0]?.name ?? 'id']: orderId }, {});
    try {
      const result = await firstValueFrom(
        this.calls.host
          .proxy({ method: read.method, url, headers: {}, body: null, identity, correlationId })
          .pipe(timeout(DRAIN_POLL_MS)),
      );
      return result.outcome === 'responded'
        ? sagaWord(result.status, result.body)
        : { kind: 'unreadable', status: result.outcome === 'tokenRejected' ? result.status : null };
    } catch {
      return { kind: 'unreadable', status: null };
    }
  }

  /**
   * A manifest process's word on the order (manifest design §6.1): one `GET` of its read with `{id}` filled, as the
   * run sends and under the watch's id. Like the saga's, it belongs to no step: a read that fails or hangs is said on
   * the strip, fails nothing, and holds a poll up by one interval at most.
   */
  async readProcess(
    process: ManifestProcess,
    orderId: string,
    identity: Identity,
    correlationId: string,
  ): Promise<ProcessRead> {
    const read = (word: ProcessWord): ProcessRead => ({ name: process.name, service: process.service, word });
    const url = buildUrl(process.url, { id: orderId }, {});
    try {
      const result = await firstValueFrom(
        this.calls.host
          .proxy({ method: 'GET', url, headers: {}, body: null, identity, correlationId })
          .pipe(timeout(DRAIN_POLL_MS)),
      );
      return read(
        result.outcome === 'responded'
          ? processWord(process.name, result.status, result.body)
          : { kind: 'unreadable', status: result.outcome === 'tokenRejected' ? result.status : null },
      );
    } catch {
      return read({ kind: 'unreadable', status: null });
    }
  }

  /**
   * Reads Inventory's reservation for the order as the user (run-locally.md) until it says Reserved, so the stock is held
   * before the cause that needs it held is applied. A 404 is the reservation not yet made and any other status than Reserved is
   * said, and both are waited out; anything else ends the step as the platform answered it.
   */
  async reservation(read: ApiOperation, run: string, identity: Identity, orderId: string): Promise<boolean> {
    if (this.calls.cancelled) return false;

    const key: StepKey = 'reserved';
    const correlationId = stepCorrelationId(run, key);
    const url = buildUrl(read.url, { [read.pathParameters[0]?.name ?? 'orderId']: orderId }, {});
    const waiting = $localize`Waiting for Inventory to reserve the stock: reading the reservation every ${RESERVATION_POLL_MS / 1000}:poll: s for up to ${RESERVATION_WATCH_MS / 1000}:cap: s.`;
    this.calls.patch(key, { state: 'running', correlationId, request: `${read.method} ${url}`, detail: waiting });
    const late = (last: string) => $localize`Not reserved after ${RESERVATION_WATCH_MS / 1000}:cap: s. ${last}:last:`;
    let sentUnderId = false;

    return this.calls.poll(key, { every: RESERVATION_POLL_MS, cap: RESERVATION_WATCH_MS, waiting, late }, async () => {
      const result = await this.calls.exchange(key, read.method, url, '', identity, correlationId, sentUnderId);
      if (result === null || this.calls.cancelled) return null;
      sentUnderId = true;
      this.calls.patch(key, { status: result.status, body: result.body });
      return reservationVerdict(result.status, result.body);
    });
  }

  /**
   * Reads the simulator's request log (run-locally.md), filtered for the script's code and this run's mark, until it
   * shows the outcome the code scripts. The simulator is anonymous and untraced, so the step has no user and no trace.
   * A log cut short, or an answer that is not a list, fails the step: it never reads as a log with nothing in it.
   */
  async carrierLog(script: Script, operations: ScenarioOperations, orderId: string): Promise<boolean> {
    const carrier = script.carrier;
    if (!carrier || this.calls.cancelled) return false;

    const key: StepKey = 'carrier';
    const bookings = operations.bookings!;
    const polls = operations.polls;
    const bookingBody = withCarrierCode(bookings.exampleBody ?? '', carrier.code, this.carrierMarker || undefined);
    const since = this.placedAt;
    const waiting = $localize`Waiting for the carrier simulator's log to show ${carrier.code}:code:: reading it every ${CARRIER_POLL_MS / 1000}:poll: s for up to ${CARRIER_WATCH_MS / 1000}:cap: s, from when the order was placed.`;
    this.calls.patch(key, { state: 'running', request: `${bookings.method} ${bookings.url}`, detail: waiting });
    const late = (last: string) => $localize`Not shown after ${CARRIER_WATCH_MS / 1000}:cap: s. ${last}:last:`;

    return this.calls.poll(key, { every: CARRIER_POLL_MS, cap: CARRIER_WATCH_MS, waiting, late }, async () => {
      const found = await this.findInCarrierLog(key, bookings, bookingBody);
      // A Cancel while a read was in flight ends the step without another read.
      if (found === null || this.calls.cancelled) return null;
      let feed: CarrierEntry[] = [];
      if (carrier.outcome === 'strange' && polls) {
        const read = await this.findInCarrierLog(key, polls, withFeedOrder(polls.exampleBody ?? '', orderId));
        if (read === null) return null;
        feed = read;
      }
      return carrierVerdict(carrier.outcome, found, feed, since);
    });
  }

  /** One `find` on the simulator, as the entries it logged; null once a failure has been recorded on the step. */
  private async findInCarrierLog(key: StepKey, operation: ApiOperation, body: string): Promise<CarrierEntry[] | null> {
    let result: ProxyResult;
    try {
      result = await firstValueFrom(
        this.calls.host.proxy({
          method: operation.method,
          url: operation.url,
          headers: {},
          body,
          identity: null,
          correlationId: null,
        }),
      );
    } catch (e: unknown) {
      this.calls.patch(key, { state: 'failed', status: null, body: null, detail: describe(e) });
      return null;
    }

    if (result.outcome !== 'responded') {
      const why =
        result.outcome === 'unreached'
          ? $localize`No answer from the carrier simulator: ${result.error}:error:`
          : $localize`The request was refused.`;
      this.calls.patch(key, { state: 'failed', status: null, body: null, detail: why });
      return null;
    }

    this.calls.patch(key, { status: result.status, body: result.body });
    const entries = result.status === 200 && !result.bodyTruncated ? carrierEntries(result.body) : null;
    if (entries === null) {
      this.calls.patch(key, {
        state: 'failed',
        detail: result.bodyTruncated
          ? $localize`The simulator's answer was longer than the proxy reads, so the log cannot be judged: its request journal has grown too large for this screen to read (clear it, or restart the carrier simulator, and run again).`
          : $localize`The simulator answered ${result.status}:status:, not a list of the requests it logged.`,
      });
    }

    return entries;
  }

  /**
   * Reads what Ordering logged when it flagged the order for review (run-locally.md, the Loki query), through the host,
   * which asks by the order's own id: nothing is sent as the user and the step has no trace. A Loki that cannot be
   * asked fails the step: it never reads as an order nobody flagged.
   */
  async reviewFlag(script: Script, orderId: string): Promise<boolean> {
    const review = script.review;
    if (!review || this.calls.cancelled) return false;

    const key: StepKey = 'flagged';
    const waiting = $localize`Waiting for Ordering to log the order as flagged for review as ${review.reason}:reason:: reading it every ${REVIEW_POLL_MS / 1000}:poll: s for up to ${REVIEW_WATCH_MS / 1000}:cap: s.`;
    this.calls.patch(key, { state: 'running', request: `GET /api/review/${orderId}`, detail: waiting });
    const late = (last: string) => $localize`Not logged after ${REVIEW_WATCH_MS / 1000}:cap: s. ${last}:last:`;

    return this.calls.poll(key, { every: REVIEW_POLL_MS, cap: REVIEW_WATCH_MS, waiting, late }, async () => {
      let view: ReviewFlagView;
      try {
        view = await firstValueFrom(this.calls.host.reviewFlags(orderId));
      } catch (e: unknown) {
        if (!this.calls.cancelled)
          this.calls.patch(key, { state: 'failed', status: null, body: null, detail: describe(e) });
        return null;
      }
      return reviewVerdict(view, review.reason, this.placedAt);
    });
  }

  /**
   * Counts the order's mail, read from the sink through the host as the Mail screen reads it, with the drain's interval
   * and cap since the send worker is asynchronous. A message is the order's by its correlation id, so a second run's is
   * never counted. The sink is anonymous and untraced, so the step has no user and no trace.
   */
  async mailCount(script: Script, orderId: string): Promise<boolean> {
    const expected = script.mail;
    if (!expected || this.calls.cancelled) return false;

    const key: StepKey = 'mail';
    const waiting = $localize`Waiting for the send worker to mail the order's events: reading the mail sink every ${DRAIN_POLL_MS / 1000}:poll: s for up to ${DRAIN_WATCH_MS / 1000}:cap: s.`;
    this.calls.patch(key, { state: 'running', request: 'GET /api/mail/messages', detail: waiting });
    const late = (last: string) => $localize`Not all sent after ${DRAIN_WATCH_MS / 1000}:cap: s. ${last}:last:`;

    return this.calls.poll(key, { every: DRAIN_POLL_MS, cap: DRAIN_WATCH_MS, waiting, late }, async () => {
      let view: MailListView;
      try {
        view = await firstValueFrom(this.calls.host.mailMessages());
      } catch (e: unknown) {
        if (!this.calls.cancelled)
          this.calls.patch(key, { state: 'failed', status: null, body: null, detail: describe(e) });
        return null;
      }
      return mailVerdict(view, orderId, expected);
    });
  }
}
