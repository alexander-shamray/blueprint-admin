import {
  ApiCatalogView,
  ApiOperation,
  ManifestScenario,
  RunbookCatalogue,
  ScenarioStepSpec,
  ScenarioValue,
} from '../../core/host/host-types';
import { StepView } from './scenario-calls';

/**
 * An adopter's scenario from the service manifest (adopter manifest design §4.7, §6.2), beside the platform's scripts: the
 * library's entry for it, the step rows the runner shows, the reads it is resolved against when chosen, the causes Run will
 * make, and the JSON paths its steps write and read. Nothing here runs a step; `ManifestScenarioRun` does.
 */

/** A runnable scenario: one the host's load checks (§5.8) found nothing in, so every field is as §4.7 shapes it. */
export interface RunnableScenario {
  key: string;
  manifest: string;
  name: string;
  title: string;
  intro: string;
  owner: string;
  steps: ScenarioStepSpec[];
}

/** One entry of the picker: a platform script's key, or a manifest scenario's, with the failures that keep it from running. */
export interface LibraryEntry {
  key: string;
  title: string;
  /** The manifest's name for a scenario; null for a platform script. */
  manifest: string | null;
  errors: string[];
}

/** The library's id for a manifest scenario (§4.7): never a platform script's, whose `ScriptKey` holds no `/`. */
export function scenarioKey(manifest: string, name: string): string {
  return `${manifest}/${name}`;
}

/** A scenario's title marked with its manifest's name, so a reader never takes an adopter's flow for the platform's (§6.2). */
export function markedTitle(manifest: string, title: string): string {
  return $localize`${title}:title: (from the manifest ${manifest}:manifest:)`;
}

/** The library's entries for a manifest's scenarios, refused ones included with their failures (§6.2). */
export function libraryEntries(manifest: string | null, scenarios: readonly ManifestScenario[]): LibraryEntry[] {
  if (!manifest) return [];
  // A refused scenario is keyed by its place, since the host lists its name as written: unnamed, clashing or outside §4.7's
  // pattern. One that passed has a name the pattern takes, which holds no `#`, and no other passed one has, so no two
  // entries share a key.
  return scenarios.map((s, i) => ({
    key: scenarioKey(manifest, s.errors.length === 0 && s.name !== null ? s.name : `#${i}`),
    title: markedTitle(manifest, s.title ?? s.name ?? $localize`scenario ${i}:index:`),
    manifest,
    errors: s.errors,
  }));
}

/** The scenario a library key names, if the host's checks passed it; null for a platform script or a refused scenario. */
export function runnableScenario(
  key: string,
  manifest: string | null,
  owner: string | null,
  scenarios: readonly ManifestScenario[],
): RunnableScenario | null {
  if (!manifest) return null;
  const found = scenarios.find((s) => s.name !== null && scenarioKey(manifest, s.name) === key);
  if (!found || found.errors.length > 0 || !found.steps) return null;
  return {
    key,
    manifest,
    name: found.name ?? '',
    title: found.title ?? '',
    intro: found.intro ?? '',
    owner: [owner, found.owner].filter((o) => o).join('; '),
    steps: found.steps,
  };
}

const KIND_WORDS: Record<ScenarioStepSpec['kind'], string> = {
  call: $localize`Call`,
  wait: $localize`Wait`,
  cause: $localize`Cause`,
  restore: $localize`Restore`,
};

/** A step's row, titled by its kind and its id (§6.2). */
export function scenarioSteps(scenario: RunnableScenario): StepView[] {
  return scenario.steps.map((step) => ({
    key: step.id,
    kind: step.kind,
    title: `${KIND_WORDS[step.kind]}: ${step.id}`,
    state: 'pending',
    correlationId: null,
    request: null,
    status: null,
    detail: '',
    regrant: null,
    body: null,
  }));
}

/** The saved value a step needs, by name; a scenario's own load check puts each before its use. */
export type Saved = ReadonlyMap<string, string | number>;

/** What a step sends a value as: a literal, or the value an earlier step saved. */
export function valueOf(spec: ScenarioValue, saved: Saved): unknown {
  return 'from' in spec ? saved.get(spec.from) : spec.value;
}

/** A step's path or query parameters, each as the text it is sent as. */
export function parameters(spec: Record<string, ScenarioValue> | undefined, saved: Saved): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [name, value] of Object.entries(spec ?? {})) {
    const v = valueOf(value, saved);
    if (v !== undefined && v !== null) out[name] = String(v);
  }
  return out;
}

/** The path's segments; the empty path is the whole body. */
function segments(path: string): string[] {
  return path === '' ? [] : path.split('.');
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** The value at a path into a parsed body (§4.7), or `undefined` where the path reaches nothing. */
export function readPath(body: unknown, path: string): unknown {
  let at: unknown = body;
  for (const segment of segments(path)) {
    if (Array.isArray(at) && /^\d+$/.test(segment)) at = at[Number(segment)];
    else if (isObject(at) && Object.prototype.hasOwnProperty.call(at, segment)) at = at[segment];
    else return undefined;
  }
  return at;
}

/**
 * A parsed body with the member at `path` set to `value` (§4.7): an existing member, or one added to an object the path
 * reaches. False where the path reaches no object, or an element an array does not have: a set never creates an array
 * or an element.
 */
export function writePath(body: unknown, path: string, value: unknown): boolean {
  const parts = segments(path);
  const last = parts.pop();
  if (last === undefined) return false;
  const parent = readPath(body, parts.join('.'));
  if (Array.isArray(parent)) {
    if (!/^\d+$/.test(last) || Number(last) >= parent.length) return false;
    parent[Number(last)] = value;
    return true;
  }
  if (!isObject(parent)) return false;
  parent[last] = value;
  return true;
}

/** A JSON value compared as JSON with a scalar, as a `wait`'s `equals` is (§4.7). */
export function equalsJson(actual: unknown, expected: string | number | boolean | null): boolean {
  return actual === expected;
}

/** A value a `save` keeps: a JSON string or number, nothing else (§4.7). */
export function savable(value: unknown): value is string | number {
  return typeof value === 'string' || typeof value === 'number';
}

/** Whether an answer's status is the one the step expects: `expect` where it names one, any 2xx where it does not. */
export function expected(status: number, expect: number | undefined): boolean {
  return expect === undefined ? status >= 200 && status < 300 : status === expect;
}

/** A cause Run will make, with the confirmation its phase takes (§6.2): the host decides, from its own read of the catalogue. */
export interface ScenarioCause {
  step: string;
  runbook: string;
  alert: string;
  impact: string;
  /** The tool's word: `none`, `confirm`, or one that takes the runbook's name typed. */
  confirmation: string;
  /** What the request must carry; null for a phase that takes nothing (`GameDayService.ConfirmationFor`). */
  confirmWith: string | null;
}

/** Each cause step of the scenario, as the game-day catalogue lists its phase; a cause it does not list is left out. */
export function causesOf(scenario: RunnableScenario, runbooks: RunbookCatalogue | null): ScenarioCause[] {
  const causes: ScenarioCause[] = [];
  for (const step of scenario.steps) {
    if (step.kind !== 'cause') continue;
    const entry = runbooks?.runbooks.find((r) => r.runbook === step.runbook);
    const phase = step.phase ? entry?.phases.find((p) => p.alert === step.phase) : entry?.phases[0];
    if (!phase) continue;
    causes.push({
      step: step.id,
      runbook: step.runbook,
      alert: phase.alert,
      impact: phase.impact,
      confirmation: phase.confirmation,
      confirmWith: phase.confirmWith,
    });
  }
  return causes;
}

/** The operations a scenario's steps send, by catalogue id, or the reasons it cannot start. */
export interface ScenarioResolution {
  operations: Record<string, ApiOperation> | null;
  missing: string[];
}

/**
 * What the load could not know, checked against the reads the page makes anyway (§5.8): each operation in the catalogue and
 * available, each `as` a realm user the host lists, each runbook and phase one the game day lists with a script, and each
 * `set` reaching into its operation's example. A scenario that fails one cannot start, with the reasons, as
 * `resolveOperations` says of a platform script.
 */
export function resolveScenario(
  scenario: RunnableScenario,
  catalog: ApiCatalogView,
  users: readonly string[],
  runbooks: RunbookCatalogue | null,
): ScenarioResolution {
  const missing: string[] = [];
  const operations: Record<string, ApiOperation> = {};
  const say = (reason: string) => {
    if (!missing.includes(reason)) missing.push(reason);
  };

  for (const step of scenario.steps) {
    if ('operation' in step) {
      const operation = catalog.operations.find((o) => o.id === step.operation);
      if (!operation) {
        say($localize`${step.operation}:id: is not in the operation catalog`);
      } else if (!operation.available) {
        const error = catalog.sources.find((s) => s.name === operation.source)?.error;
        const reason = $localize`${step.operation}:id: is unavailable: its service's document did not load`;
        say(error ? $localize`${reason}:reason:: ${error}:error:` : reason);
      } else {
        operations[step.operation] = operation;
        if (step.kind === 'call') setsReach(step.id, operation, step.set ?? [], say);
      }
      // A null `as` is absent, as the host's load checks read it: the step sends as the run's own user.
      if (step.as != null && !users.includes(step.as)) {
        say(
          $localize`${step.as}:user: is not a realm user the host lists, so step ${step.id}:step: has nobody to send as`,
        );
      }
    }
    if (step.kind === 'cause' || step.kind === 'restore') {
      if (runbooks === null || runbooks.error !== null) {
        say($localize`The game day's runbooks could not be read, so ${step.runbook}:runbook: cannot be checked`);
        continue;
      }
      const entry = runbooks.runbooks.find((r) => r.runbook === step.runbook);
      if (!entry) say($localize`The game day lists no runbook ${step.runbook}:runbook:`);
      else if (!entry.script) say($localize`${step.runbook}:runbook: has no script: ${entry.reason ?? ''}:reason:`);
      else if (step.kind === 'cause' && step.phase && !entry.phases.some((p) => p.alert === step.phase)) {
        say($localize`${step.runbook}:runbook:'s script causes no phase ${step.phase}:phase:`);
      }
    }
  }
  return { operations: missing.length === 0 ? operations : null, missing };
}

/** Each `set` of a call reaches into its operation's example; an operation with no example takes none (§4.7, §5.8). */
function setsReach(
  step: string,
  operation: ApiOperation,
  sets: readonly { field: string }[],
  say: (reason: string) => void,
): void {
  if (sets.length === 0) return;
  let example: unknown;
  try {
    example = operation.exampleBody === null ? undefined : JSON.parse(operation.exampleBody);
  } catch {
    example = undefined;
  }
  if (example === undefined) {
    say($localize`Step ${step}:step: sets fields, but ${operation.id}:id: has no JSON example body to set them in`);
    return;
  }
  for (const set of sets) {
    if (!writePath(example, set.field, null)) {
      say(
        $localize`Step ${step}:step: sets ${set.field}:field:, which reaches no object in ${operation.id}:id:'s example`,
      );
    }
  }
}
