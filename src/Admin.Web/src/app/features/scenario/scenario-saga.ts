import { ProcessRead } from './scenario-processes';
import { CANCELLATIONS, TIMELINE_STEPS, TimelineStep, secondsBetween } from './scenario-verdicts';

/** One successful order read of a run, with the console's own clock beside the platform's, so the strip can say when it last looked. */
export interface SagaRead {
  /** `Date.now()` when the read answered: the console's clock, the only one that says how long ago the strip looked. */
  readAt: number;
  status: string;
  /** The BFF's `asOf`: when it knew the order so, by the platform's clock. */
  asOf: string;
  timeline: Record<TimelineStep, string | null>;
  /** The saga's own word on the order, read straight after the BFF's; null where the catalog has no such read. */
  saga: SagaWord | null;
  /** Each manifest process's word on the order, read beside the saga's (adopter manifest design §6.1); empty with none. */
  processes: ProcessRead[];
}

/**
 * What Ordering's `GET /v1/orders/{id}/saga` said (blueprint-backend `SagaStateView`). A 404 is no row, which
 * the backend's §9.6 reads as a finalised saga or an order it never saw, alike; any other answer is unreadable and
 * is shown as what it was, never as a state.
 */
export type SagaWord =
  | { kind: 'row'; state: string; startedAt: string; stateEnteredAt: string | null; cancelReason: string | null }
  | { kind: 'none' }
  | { kind: 'unreadable'; status: number | null };

/** The saga read's answer for a status and a body. */
export function sagaWord(status: number, body: string): SagaWord {
  if (status === 404) return { kind: 'none' };
  if (status !== 200) return { kind: 'unreadable', status };
  try {
    const parsed: unknown = JSON.parse(body);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return { kind: 'unreadable', status };
    const o = parsed as Record<string, unknown>;
    const reason = o['cancelReason'];
    if (typeof o['currentState'] !== 'string' || typeof o['startedAt'] !== 'string')
      return { kind: 'unreadable', status };
    if (reason !== null && reason !== undefined && typeof reason !== 'string') return { kind: 'unreadable', status };
    // Null for an instance an older release wrote, and §9.6 has a reader take that as unknown, never as `startedAt`.
    const entered = o['stateEnteredAt'] ?? null;
    if (entered !== null && typeof entered !== 'string') return { kind: 'unreadable', status };
    return {
      kind: 'row',
      state: o['currentState'],
      startedAt: o['startedAt'],
      stateEnteredAt: entered,
      cancelReason: reason ?? null,
    };
  } catch {
    return { kind: 'unreadable', status };
  }
}

/**
 * Where the saga's state and the buyer's status meet, copied from blueprint-backend `09-messaging.md` §9.6, *Reading
 * the saga's state*: the state (null is no row), the statuses that are its own at rest, and those that can run ahead
 * until it consumes the same event. Any other pair is a difference of fact. A drift test holds it to that table.
 */
export const SAGA_PAIRS: readonly (readonly [string | null, readonly string[], readonly string[]])[] = [
  ['AwaitingStock', ['placed'], ['cancelled', 'declined']],
  ['AwaitingPayment', ['placed'], ['cancelled', 'declined']],
  ['EndingPayment', ['placed'], ['cancelled', 'declined']],
  ['AwaitingPrice', ['placed'], ['cancelled', 'declined']],
  ['AwaitingConfirmation', ['placed'], ['confirmed', 'dispatched', 'cancelled', 'out_of_stock']],
  ['Confirmed', ['confirmed'], ['dispatched', 'cancelled', 'out_of_stock']],
  ['Compensating', ['placed', 'confirmed'], ['cancelled', 'out_of_stock', 'declined', 'dispatched']],
  [null, ['dispatched', 'delivered', 'cancelled', 'out_of_stock', 'declined', 'placed'], ['confirmed']],
];

/** The saga's word in words, for the strip and the export. */
export function sagaText(word: SagaWord): string {
  switch (word.kind) {
    case 'row':
      return word.state;
    case 'none':
      return $localize`no row (a finalised saga, or an order it never saw)`;
    case 'unreadable':
      return word.status === null
        ? $localize`unreadable (no answer)`
        : $localize`unreadable (answered ${word.status}:status:)`;
  }
}

/** What a pairing means, in the words the strip and the export both use. */
export function pairingText(pairing: Pairing): string {
  switch (pairing) {
    case 'agree':
      return $localize`The two agree: the same state in the saga's words and the buyer's.`;
    case 'ahead':
      return $localize`The buyer's status is ahead of the saga's state, which the backend expects until the saga has consumed the same event. If it stays so, the stuck-saga runbook is the next read.`;
    case 'differs':
      return $localize`The saga's state and the buyer's status are a pair the backend's table does not allow: a difference of fact, in the saga or in the BFF.`;
    case 'unknown':
      return $localize`This pair is not in the backend's table, so nothing is claimed about it.`;
  }
}

/**
 * `agree`: the same thing in two vocabularies. `ahead`: the buyer's status is one the saga has yet to catch up to,
 * expected for a while. `differs`: a pair the table does not allow, a fact to chase (the backend's stuck-saga runbook).
 * `unknown`: a state the table does not name, or a read that gave none, so nothing is claimed.
 */
export type Pairing = 'agree' | 'ahead' | 'differs' | 'unknown';

export function pairing(saga: SagaWord | null, buyer: string): Pairing {
  if (saga === null || saga.kind === 'unreadable') return 'unknown';
  const row = SAGA_PAIRS.find(([state]) => state === (saga.kind === 'row' ? saga.state : null));
  if (!row) return 'unknown';
  if (row[1].includes(buyer)) return 'agree';
  return row[2].includes(buyer) ? 'ahead' : 'differs';
}

/** How long a status may stay as it is, across reads, before the strip calls the saga stalled; no saga step of the fakes or of `run-locally.md`'s happy path takes this long. */
export const STALL_AFTER_MS = 30_000;

/** The statuses the saga does not leave, so an unchanged read of one is an end and not a stall. */
const SETTLED: readonly string[] = ['delivered', ...CANCELLATIONS];

export interface SagaTransition {
  from: TimelineStep;
  to: TimelineStep;
  /** Seconds between the two stamps the order read carries; null where either is unreadable. */
  seconds: number | null;
}

/** What the strip shows: the last state read and when, the time each transition took, and whether the state has stood still. */
export interface SagaStrip {
  status: string;
  readAt: number;
  asOf: string;
  reads: number;
  transitions: SagaTransition[];
  /** From the first of the trailing reads that show this status to the last, on the console's clock. */
  unchangedForMs: number;
  /** How many trailing reads show this status, the last included: the reads it has stood unchanged across. */
  unchangedReads: number;
  stalled: boolean;
  /** The platform's stamp for the step the buyer's status is at, or null where the order read carries none. */
  statusChangedAt: string | null;
  /** The saga's word at the last read; null where the catalog has no saga read. */
  saga: SagaWord | null;
  /** The saga's own stamp for entering the state of the last read, by the platform's clock; null where it gave none. */
  sagaEnteredAt: string | null;
  /** When the console first saw the saga in this state (or no row), in the trailing reads: all there is with no stamp. */
  sagaSeenAt: number | null;
  pairing: Pairing | null;
  /** The manifest's processes as the last read answered them; none is ever marked late (adopter manifest design §6.1). */
  processes: ProcessRead[];
}

/** The step of an order read's timeline that a buyer status stands at: the two refusals are cancellations. */
function stepOf(status: string): TimelineStep | null {
  if (CANCELLATIONS.includes(status)) return 'cancelled';
  return (TIMELINE_STEPS as readonly string[]).includes(status) ? (status as TimelineStep) : null;
}

/** Whether two reads have the saga in the same place: the same state, or both with no row. */
function sameSaga(a: SagaWord | null, b: SagaWord | null): boolean {
  if (a === null || b === null) return a === b;
  if (a.kind !== b.kind) return false;
  return a.kind !== 'row' || (b.kind === 'row' && a.state === b.state);
}

/** The strip for a run's reads, oldest first, or null before the first one. A transition's time is the platform's two stamps, never the console's polls. */
export function sagaStrip(reads: readonly SagaRead[]): SagaStrip | null {
  const last = reads.at(-1);
  if (!last) return null;

  let first = last;
  let unchangedReads = 1;
  for (let i = reads.length - 2; i >= 0 && reads[i].status === last.status; i--, unchangedReads++) first = reads[i];

  const stamped = TIMELINE_STEPS.filter((step) => last.timeline[step] !== null);
  const transitions: SagaTransition[] = [];
  for (let i = 1; i < stamped.length; i++) {
    transitions.push({
      from: stamped[i - 1],
      to: stamped[i],
      seconds: secondsBetween(last.timeline[stamped[i - 1]], last.timeline[stamped[i]]!),
    });
  }

  let sagaFirst = last;
  for (let i = reads.length - 2; i >= 0 && sameSaga(reads[i].saga, last.saga); i--) sagaFirst = reads[i];

  const step = stepOf(last.status);
  const unchangedForMs = last.readAt - first.readAt;
  return {
    statusChangedAt: step === null ? null : last.timeline[step],
    saga: last.saga,
    sagaEnteredAt: last.saga?.kind === 'row' ? last.saga.stateEnteredAt : null,
    // An unreadable answer saw no state, so it has no "seen so" to claim.
    sagaSeenAt: last.saga === null || last.saga.kind === 'unreadable' ? null : sagaFirst.readAt,
    pairing: last.saga === null ? null : pairing(last.saga, last.status),
    processes: last.processes,
    status: last.status,
    readAt: last.readAt,
    asOf: last.asOf,
    reads: reads.length,
    transitions,
    unchangedForMs,
    unchangedReads,
    stalled: unchangedForMs >= STALL_AFTER_MS && !SETTLED.includes(last.status),
  };
}
