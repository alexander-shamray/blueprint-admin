/**
 * What a manifest process's read answered (adopter manifest design §6.1), in the shape blueprint-backend's
 * `ProcessState` gives it (ADR-277): the state, when the platform says the instance entered it, and what it is still
 * owed, the codes as the service wrote them. A 404 is no instance kept, which `MapProcessState` answers for an
 * instance its service removed on finishing and an id it never saw alike. Anything else is unreadable: never a state,
 * and never a failed run.
 */
export type ProcessWord =
  | { kind: 'state'; state: string; since: string | null; waitsFor: string[] }
  | { kind: 'none' }
  | { kind: 'unreadable'; status: number | null; named?: string };

/** One process's word at one of the run's order reads. */
export interface ProcessRead {
  name: string;
  service: string;
  word: ProcessWord;
}

/** The read's answer for a status and a body, held to the row's process `name`. */
export function processWord(name: string, status: number, body: string): ProcessWord {
  if (status === 404) return { kind: 'none' };
  if (status !== 200) return { kind: 'unreadable', status };
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return { kind: 'unreadable', status };
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return { kind: 'unreadable', status };
  const o = parsed as Record<string, unknown>;
  const { process, id, state, since, waitsFor } = o;
  if (
    typeof process !== 'string' ||
    typeof id !== 'string' ||
    typeof state !== 'string' ||
    (since !== null && typeof since !== 'string') ||
    !Array.isArray(waitsFor) ||
    !waitsFor.every((w) => typeof w === 'string')
  ) {
    return { kind: 'unreadable', status };
  }
  // The members a service adds beside the shared ones are not read: the console knows no service's own words.
  if (process !== name) return { kind: 'unreadable', status, named: process };
  return { kind: 'state', state, since, waitsFor };
}

/** The process's word in words, for the strip and the export. */
export function processText(word: ProcessWord): string {
  switch (word.kind) {
    case 'state':
      return word.state;
    case 'none':
      return $localize`no instance kept (one its service removed on finishing, or an id it never saw)`;
    case 'unreadable':
      if (word.named !== undefined) return $localize`unreadable (answered for the process ${word.named}:process:)`;
      return word.status === null
        ? $localize`unreadable (no answer)`
        : $localize`unreadable (answered ${word.status}:status:)`;
  }
}

/** When the instance entered its state, by the platform's clock; a null `since` is unknown, never the console's time. */
export function sinceText(word: ProcessWord): string {
  if (word.kind !== 'state') return '';
  return word.since === null
    ? $localize`unknown (the service does not say)`
    : $localize`${word.since}:since: (the platform's clock)`;
}

/** What the instance is still owed, as its service's codes. */
export function waitsForText(word: ProcessWord): string {
  if (word.kind !== 'state') return '';
  return word.waitsFor.length === 0 ? $localize`nothing` : word.waitsFor.join(', ');
}
