import { firstValueFrom, takeUntil, timer } from 'rxjs';
import { ApiCatalogView, ApiOperation, Identity, JobSummary, ScenarioStepSpec } from '../../core/host/host-types';
import { DRAIN_POLL_MS } from '../api/api-client';
import { buildUrl, withFreshCommandId } from '../api/request-builder';
import { ScenarioCalls, describe } from './scenario-calls';
import {
  RunnableScenario,
  equalsJson,
  expected,
  parameters,
  readPath,
  savable,
  valueOf,
  writePath,
} from './scenario-manifest';
import { ProcessRead, processText } from './scenario-processes';
import { SCENARIO_OPERATIONS, stepCorrelationId } from './scenario-run';
import { OrderRead, PollVerdict, orderRead } from './scenario-verdicts';
import { ScenarioWaits } from './scenario-waits';

/** How often a cause's or a restore's job is read for its end. */
export const JOB_POLL_MS = 2000;

/**
 * The longest a cause's job is waited for before its restore is sent: the host's own cap on a game-day half
 * (`GameDayService.Cap`), past which it has stopped the job itself. Until the cause's job ends it holds `ComposeGate`, and
 * the host would refuse the restore 409.
 */
export const CAUSE_CAP_MS = 10 * 60_000;

type CallStep = Extract<ScenarioStepSpec, { kind: 'call' }>;
type OperationWait = Extract<ScenarioStepSpec, { kind: 'wait'; operation: string }>;
type ProcessWait = Extract<ScenarioStepSpec, { kind: 'wait'; process: string }>;
type CauseStep = Extract<ScenarioStepSpec, { kind: 'cause' }>;
type RestoreStep = Extract<ScenarioStepSpec, { kind: 'restore' }>;

/** What one run of a scenario is handed: what the page resolved before Run, and who it sends as. */
export interface ScenarioRunInput {
  scenario: RunnableScenario;
  operations: Readonly<Record<string, ApiOperation>>;
  run: string;
  /** The run's own user, the page's picker's, which a step with no `as` sends as. */
  identity: Identity;
  /** What each cause step's confirmation was answered with before Run, by step id. */
  confirmations: Readonly<Record<string, string>>;
  /** The catalog the page read, whose BFF order read and saga read the strip sends once `order` is saved, where it has them. */
  catalog: ApiCatalogView | null;
}

/**
 * A manifest scenario's steps (adopter manifest design §4.7, §6.2): calls and operation waits through the host's proxy
 * under each step's correlation id, causes and restores as the Runbooks screen sends them. The first step that fails
 * ends the run, but for the restores, which run whatever came before them and are not stopped by Cancel.
 */
export class ManifestScenarioRun {
  private readonly saved = new Map<string, string | number>();
  /** The runbooks still to be restored, each with the last job the host took for it: a restore waits for that job to end. */
  private readonly caused = new Map<string, string>();
  /** The runbooks a restore of this run put back, so that a later restore of one says why it sends nothing. */
  private readonly restored = new Set<string>();

  constructor(
    private readonly calls: ScenarioCalls,
    private readonly waits: ScenarioWaits,
    private readonly uuid: () => string,
  ) {}

  async run(input: ScenarioRunInput): Promise<void> {
    this.saved.clear();
    this.caused.clear();
    this.restored.clear();
    let stopped = false;

    for (const step of input.scenario.steps) {
      if (step.kind === 'restore') {
        // A restore that fails fails the run: no call or wait after it is sent, but later restores still are.
        if (!(await this.restore(step))) stopped = true;
        continue;
      }
      if (stopped || this.calls.cancelled) continue;
      if (!(await this.step(step, input))) stopped = true;
    }
  }

  private step(step: Exclude<ScenarioStepSpec, RestoreStep>, input: ScenarioRunInput): Promise<boolean> {
    switch (step.kind) {
      case 'call':
        return this.call(step, input);
      case 'cause':
        return this.cause(step, input.confirmations[step.id] ?? null);
      default:
        return 'process' in step ? this.processWait(step, input) : this.operationWait(step, input);
    }
  }

  /**
   * The identity a step sends as: its `as`, a realm user the host holds the password of, or the run's own where it has
   * none, a null `as` included, which the host's load checks read as absent.
   */
  private identityOf(as: string | null | undefined, input: ScenarioRunInput): Identity {
    return as == null ? input.identity : { username: as, password: null };
  }

  /** The URL a step sends to, or the step's failure for a required path parameter left unfilled. */
  private urlOf(step: CallStep | OperationWait, operation: ApiOperation): string | null {
    const path = parameters(step.path, this.saved);
    const unfilled = operation.pathParameters.filter((p) => p.required && !(p.name in path)).map((p) => p.name);
    if (unfilled.length > 0) {
      this.calls.patch(step.id, {
        state: 'failed',
        detail: $localize`The path parameter ${unfilled.join(', ')}:names: is not filled, so nothing was sent.`,
      });
      return null;
    }
    return buildUrl(operation.url, path, parameters(step.query, this.saved));
  }

  /**
   * The operation's example with a fresh command id where it carries one, then each `set` in order (§4.7); null once a
   * set that reaches no object has failed the step. An operation with no example sends no body.
   */
  private bodyOf(step: CallStep, operation: ApiOperation): string | null {
    if (operation.exampleBody === null) return '';
    const fresh = operation.hasCommandId
      ? withFreshCommandId(operation.exampleBody, this.uuid())
      : operation.exampleBody;
    if (!step.set?.length) return fresh;
    let body: unknown;
    try {
      body = JSON.parse(fresh);
    } catch {
      this.calls.patch(step.id, {
        state: 'failed',
        detail: $localize`The example body is not JSON, so nothing can be set in it.`,
      });
      return null;
    }
    for (const set of step.set) {
      if (!writePath(body, set.field, valueOf(set, this.saved))) {
        this.calls.patch(step.id, {
          state: 'failed',
          detail: $localize`${set.field}:field: reaches no object in the example body, so nothing was sent.`,
        });
        return null;
      }
    }
    return JSON.stringify(body, null, 2);
  }

  private async call(step: CallStep, input: ScenarioRunInput): Promise<boolean> {
    const operation = input.operations[step.operation];
    const url = this.urlOf(step, operation);
    const body = url === null ? null : this.bodyOf(step, operation);
    if (url === null || body === null) return false;

    const correlationId = stepCorrelationId(input.run, step.id);
    this.calls.patch(step.id, { state: 'running', correlationId, request: `${operation.method} ${url}` });
    const identity = this.identityOf(step.as, input);
    const result = await this.calls.exchange(step.id, operation.method, url, body, identity, correlationId);
    if (result === null) return false;
    this.calls.patch(step.id, { status: result.status, body: result.body });

    if (!expected(result.status, step.expect)) {
      this.calls.patch(step.id, { state: 'failed', detail: this.notExpected(result.status, step.expect) });
      return false;
    }

    const saved: string[] = [];
    for (const [name, path] of Object.entries(step.save ?? {})) {
      const value = readPath(parsed(result.body), path);
      if (!savable(value)) {
        this.calls.patch(step.id, {
          state: 'failed',
          detail: $localize`Answered ${result.status}:status:, but with no string or number at ${path || $localize`the whole body`}:path: to save as ${name}:name:.`,
        });
        return false;
      }
      this.saved.set(name, value);
      saved.push(`${name} = ${value}`);
    }

    this.calls.patch(step.id, {
      state: 'ok',
      detail:
        saved.length === 0
          ? $localize`Answered ${result.status}:status:.`
          : $localize`Answered ${result.status}:status:; saved ${saved.join(', ')}:saved:.`,
    });
    return true;
  }

  private notExpected(status: number, expect: number | undefined): string {
    return expect === undefined
      ? $localize`Answered ${status}:status:, not a 2xx.`
      : $localize`Answered ${status}:status:, not the ${expect}:expect: the step expects.`;
  }

  /**
   * One poll of the strip once `order` is saved (§4.7, *The run's order*; §6.2), under the step's id and belonging to no
   * step: the BFF's order read, a request of its own here since a scenario's wait reads something else, then the saga's
   * and each process's. Resolves to the process reads, which a process `wait` takes rather than sending them twice.
   */
  private async strip(input: ScenarioRunInput, identity: Identity, correlationId: string): Promise<ProcessRead[]> {
    const saved = this.saved.get('order');
    if (saved === undefined) return [];
    const orderId = String(saved);
    const readAt = Date.now();
    const [order, saga, processes] = await Promise.all([
      this.readOrder(this.available(input, SCENARIO_OPERATIONS.read), orderId, identity, correlationId),
      this.waits.readSaga(this.available(input, SCENARIO_OPERATIONS.saga), orderId, identity, correlationId),
      Promise.all(this.waits.processes.map((p) => this.waits.readProcess(p, orderId, identity, correlationId))),
    ]);
    if (order) {
      this.waits.keepRead({
        readAt,
        status: order.status,
        asOf: order.asOf,
        timeline: order.timeline,
        saga,
        processes,
      });
    }
    return processes;
  }

  /** A strip read the catalog holds and has available; the strip goes without one it lacks. */
  private available(input: ScenarioRunInput, id: string): ApiOperation | undefined {
    return input.catalog?.operations.find((o) => o.id === id && o.available);
  }

  /** The BFF's order read for the strip, belonging to no step: null where the catalog has none or it answered no order. */
  private async readOrder(
    read: ApiOperation | undefined,
    orderId: string,
    identity: Identity,
    correlationId: string,
  ): Promise<OrderRead | null> {
    if (!read || this.calls.cancelled) return null;
    const url = buildUrl(read.url, { [read.pathParameters[0]?.name ?? 'id']: orderId }, {});
    const result = await this.calls.read(read.method, url, identity, correlationId);
    return result?.outcome === 'responded' && result.status === 200 ? orderRead(result.body) : null;
  }

  /**
   * Reads the operation until its `field` equals `equals` (§4.7). A 404 before the first answer that is `expect` is read
   * again, as the order read waits out a BFF that has not yet learned of the order; any other answer that is not `expect`
   * ends the step as it was answered.
   */
  private async operationWait(step: OperationWait, input: ScenarioRunInput): Promise<boolean> {
    const operation = input.operations[step.operation];
    const url = this.urlOf(step, operation);
    if (url === null) return false;

    const correlationId = stepCorrelationId(input.run, step.id);
    const identity = this.identityOf(step.as, input);
    const waiting = $localize`Waiting for ${step.field || $localize`the whole body`}:field: to equal ${JSON.stringify(step.equals)}:equals:: reading every ${DRAIN_POLL_MS / 1000}:poll: s for up to ${step.within}:cap: s.`;
    this.calls.patch(step.id, {
      state: 'running',
      correlationId,
      request: `${operation.method} ${url}`,
      detail: waiting,
    });
    let answered = false;
    let sent = false;

    return this.calls.poll(step.id, this.timing(step, waiting), async (): Promise<PollVerdict | null> => {
      await this.strip(input, input.identity, correlationId);
      // A Cancel while the strip's reads were out sends nothing more (§6.2).
      if (this.calls.cancelled) return null;
      const result = await this.calls.exchange(step.id, operation.method, url, '', identity, correlationId, sent);
      if (result === null || this.calls.cancelled) return null;
      sent = true;
      this.calls.patch(step.id, { status: result.status, body: result.body });

      if (!expected(result.status, step.expect)) {
        if (result.status === 404 && !answered) {
          return { kind: 'waiting', detail: $localize`Answered 404: not there yet.` };
        }
        return { kind: 'failed', reason: this.notExpected(result.status, step.expect) };
      }
      answered = true;
      const value = readPath(parsed(result.body), step.field);
      const shown = value === undefined ? $localize`nothing` : JSON.stringify(value);
      return equalsJson(value, step.equals)
        ? {
            kind: 'reached',
            detail: $localize`Answered ${result.status}:status: with ${step.field || $localize`the whole body`}:field: = ${shown}:value:.`,
          }
        : {
            kind: 'waiting',
            detail: $localize`Last read: ${step.field || $localize`the whole body`}:field: = ${shown}:value:.`,
          };
    });
  }

  /**
   * Reads the process, as the strip reads it in the same poll, until its state is `state` (§4.7). *No instance kept* and
   * *unreadable* are read again, never a reached state.
   */
  private async processWait(step: ProcessWait, input: ScenarioRunInput): Promise<boolean> {
    const correlationId = stepCorrelationId(input.run, step.id);
    const process = this.waits.processes.find((p) => p.name === step.process);
    const waiting = $localize`Waiting for ${step.process}:process: to be ${step.state}:state:: reading it every ${DRAIN_POLL_MS / 1000}:poll: s for up to ${step.within}:cap: s.`;
    this.calls.patch(step.id, {
      state: 'running',
      correlationId,
      request: process ? `GET ${process.url}` : null,
      detail: waiting,
    });

    return this.calls.poll(step.id, this.timing(step, waiting), async (): Promise<PollVerdict | null> => {
      const reads = await this.strip(input, input.identity, correlationId);
      if (this.calls.cancelled) return null;
      const word = reads.find((r) => r.name === step.process)?.word;
      if (word?.kind === 'state' && word.state === step.state) {
        return { kind: 'reached', detail: $localize`${step.process}:process: is ${step.state}:state:.` };
      }
      return {
        kind: 'waiting',
        detail: $localize`Last read: ${word ? processText(word) : $localize`no read`}:word:.`,
      };
    });
  }

  private timing(step: { within: number }, waiting: string) {
    return {
      every: DRAIN_POLL_MS,
      cap: step.within * 1000,
      waiting,
      late: (last: string) => $localize`Not reached after ${step.within}:cap: s. ${last}:last:`,
    };
  }

  /** The game day's cause, sent as the Runbooks screen sends it with the confirmation given before Run (§4.7). */
  private async cause(step: CauseStep, confirm: string | null): Promise<boolean> {
    const request = `POST /api/runbooks/${step.runbook}/cause`;
    this.calls.patch(step.id, {
      state: 'running',
      request,
      detail: $localize`Asking the host to cause ${step.runbook}:runbook:.`,
    });
    let job: JobSummary;
    try {
      job = await firstValueFrom(this.calls.host.runbookCause(step.runbook, step.phase ?? null, confirm));
    } catch (e: unknown) {
      if (!this.calls.cancelled) this.calls.patch(step.id, { state: 'failed', detail: describe(e) });
      return false;
    }
    this.caused.set(step.runbook, job.id);
    this.restored.delete(step.runbook);
    return this.followJob(step, job, false);
  }

  /**
   * The runbook's restore (§4.7), whatever happened before it and whatever Cancel said, for a runbook whose cause the host
   * took, once the cause's job has ended: a cause cut short by Cancel or by its `within` still holds `ComposeGate`, and a
   * restore sent beside it would be refused. A restore that fails fails the run, and a later restore of the same runbook
   * is sent again.
   */
  private async restore(step: RestoreStep): Promise<boolean> {
    const lastJob = this.caused.get(step.runbook);
    if (lastJob === undefined) {
      this.calls.patch(step.id, {
        state: 'skipped',
        detail: this.restored.has(step.runbook)
          ? $localize`${step.runbook}:runbook: was already restored by an earlier step.`
          : $localize`The host never took the cause of ${step.runbook}:runbook:, so nothing was changed.`,
      });
      return true;
    }
    await this.jobEnded(step, lastJob);
    this.calls.patch(step.id, {
      state: 'running',
      request: `POST /api/runbooks/${step.runbook}/restore`,
      detail: $localize`Asking the host to restore ${step.runbook}:runbook:.`,
    });
    let job: JobSummary;
    try {
      job = await firstValueFrom(this.calls.host.runbookRestore(step.runbook));
    } catch (e: unknown) {
      this.calls.patch(step.id, {
        state: 'failed',
        detail: $localize`The restore was refused: ${describe(e)}:error: The Runbooks screen has Undo.`,
      });
      return false;
    }
    this.caused.set(step.runbook, job.id);
    if (!(await this.followJob(step, job, true))) return false;
    this.caused.delete(step.runbook);
    this.restored.add(step.runbook);
    return true;
  }

  /**
   * Reads the runbook's last job until it has exited, whatever Cancel said, for at most the host's own cap on it: the
   * cause's, or an earlier restore's that outlasted its step. A read that fails ends the wait, and the restore is sent to
   * say what the host makes of it.
   */
  private async jobEnded(step: RestoreStep, job: string): Promise<void> {
    const deadline = Date.now() + CAUSE_CAP_MS;
    for (;;) {
      let state: JobSummary['state'];
      try {
        state = (await firstValueFrom(this.calls.host.job(job))).summary.state;
      } catch {
        return;
      }
      if (state === 'Exited' || Date.now() >= deadline) return;
      this.calls.patch(step.id, {
        state: 'running',
        detail: $localize`Waiting for job ${job}:job: to end before restoring ${step.runbook}:runbook:.`,
      });
      await firstValueFrom(timer(JOB_POLL_MS), { defaultValue: undefined });
    }
  }

  /**
   * Reads the job until it exits, within the step's `within`. A cause's wait ends on Cancel; a restore's does not, since
   * it puts back what the cause broke.
   */
  private async followJob(step: CauseStep | RestoreStep, job: JobSummary, restoring: boolean): Promise<boolean> {
    const deadline = Date.now() + step.within * 1000;
    this.calls.patch(step.id, {
      detail: $localize`Job ${job.id}:job: running: ${job.commandLine}:command:`,
    });
    for (;;) {
      if (!restoring && this.calls.cancelled) return false;
      let summary: JobSummary;
      try {
        summary = (await firstValueFrom(this.calls.host.job(job.id))).summary;
      } catch (e: unknown) {
        this.calls.patch(step.id, { state: 'failed', detail: describe(e) });
        return false;
      }
      if (summary.state === 'Exited') {
        const ok = summary.exitCode === 0;
        this.calls.patch(step.id, {
          state: ok ? 'ok' : 'failed',
          status: summary.exitCode,
          detail: ok
            ? $localize`Job ${job.id}:job: ended: ${job.commandLine}:command:`
            : $localize`Job ${job.id}:job: exited ${summary.exitCode ?? $localize`with no code`}:code:: ${job.commandLine}:command:`,
        });
        return ok;
      }
      if (Date.now() >= deadline) {
        this.calls.patch(step.id, {
          state: 'failed',
          detail: $localize`Job ${job.id}:job: had not ended after ${step.within}:cap: s; the host stops it at its own cap.`,
        });
        return false;
      }
      const tick = timer(JOB_POLL_MS);
      await firstValueFrom(restoring ? tick : tick.pipe(takeUntil(this.calls.stopped)), { defaultValue: undefined });
    }
  }
}

/** An answer's body as JSON, or undefined where it is not. */
function parsed(body: string): unknown {
  try {
    return JSON.parse(body);
  } catch {
    return undefined;
  }
}
