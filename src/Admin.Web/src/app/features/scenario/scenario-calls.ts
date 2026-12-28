import { signal } from '@angular/core';
import { Subject, firstValueFrom, takeUntil, timeout, timer } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { ApiOperation, Identity, ProxyResult, ScenarioStepSpec, TokenClockView } from '../../core/host/host-types';
import { DRAIN_POLL_MS } from '../api/api-client';
import { buildUrl } from '../api/request-builder';
import { idFrom } from './scenario-bodies';
import { SCRIPTS, STEP_TITLES, ScriptKey, StepKey, stepCorrelationId } from './scenario-run';
import { PollVerdict } from './scenario-verdicts';

export type StepState = 'pending' | 'running' | 'ok' | 'failed' | 'skipped';

export interface StepView {
  /** A platform script's step key, or a manifest scenario step's `id` (adopter manifest design §4.7). */
  key: string;
  /** A manifest scenario step's kind; absent on a platform script's step, whose key says what it is. */
  kind?: ScenarioStepSpec['kind'];
  title: string;
  state: StepState;
  /** Null until the step sends, and for the drain step, which asks the broker rather than the platform's HTTP surface. */
  correlationId: string | null;
  /** Method and URL as sent. */
  request: string | null;
  status: number | null;
  detail: string;
  /** Said when the host minted a new token for this step because the one it held was near or past expiry. */
  regrant: string | null;
  body: string | null;
}

type Responded = Extract<ProxyResult, { outcome: 'responded' }>;

export function initialSteps(script: ScriptKey): StepView[] {
  return SCRIPTS[script].steps.map((key) => ({
    key,
    title: STEP_TITLES[key],
    state: 'pending',
    correlationId: null,
    request: null,
    status: null,
    detail: '',
    regrant: null,
    body: null,
  }));
}

/** What a run says of itself to a screen reader: the step it is on, or how it ended; empty before a run. */
export function announce(steps: readonly StepView[], finished: boolean, cancelled: boolean): string {
  const running = steps.find((s) => s.state === 'running');
  if (running) return $localize`${running.title}:title:: running`;
  const failed = steps.find((s) => s.state === 'failed');
  if (failed) return $localize`Run stopped: ${failed.title}:title: failed. ${failed.detail}:detail:`;
  if (steps.every((s) => s.state === 'ok')) return $localize`Run complete: every step succeeded.`;
  // A Cancel while a send is out lets it finish, so a run can end early with no step failed.
  if (!finished) return '';
  return cancelled
    ? $localize`Run cancelled: the steps left were not run.`
    : $localize`Run ended: some steps were not run.`;
}

/** The run's steps as the screens show them, the Cancel that ends them, and the calls they make through the proxy. */
export class ScenarioCalls {
  readonly steps = signal<StepView[]>(initialSteps('deliver'));

  /**
   * Ends the drain's and the watches' polls on Cancel, and no step after them is sent. A send already out is left to
   * finish, and a placed order the cancel script was about to cancel is still cancelled, so a Cancel never strands an
   * order that script meant to undo.
   */
  readonly stopped = new Subject<void>();

  /**
   * True once Cancel was pressed and no further step is to be sent. It ends the polls and stops the steps; it does not
   * stop the `restore` step, which undoes a change to the stack and so runs whatever happened, nor the packing under a
   * claim already sent (`packOrder`).
   */
  cancelled = false;

  /** Whether this run has sent as its user yet: a token missing after that has expired, not never been minted. */
  private sentThisRun = false;

  constructor(readonly host: HostClient) {}

  /** A new run: nothing sent, nothing cancelled. */
  begin(): void {
    this.sentThisRun = false;
    this.cancelled = false;
  }

  cancel(): void {
    this.cancelled = true;
    this.stopped.next();
  }

  patch(key: string, change: Partial<StepView>): void {
    this.steps.update((all) => all.map((s) => (s.key === key ? { ...s, ...change } : s)));
  }

  /**
   * Reads every `every` ms until the verdict is reached or failed, or `cap` ms have passed, saying after each read what it
   * last saw. `read` resolves to null once it has recorded a failure on the step, or on a Cancel: the poll then ends with no
   * mark of its own.
   */
  async poll(
    key: string,
    { every, cap, waiting, late }: { every: number; cap: number; waiting: string; late: (last: string) => string },
    read: () => Promise<PollVerdict | null>,
  ): Promise<boolean> {
    const deadline = Date.now() + cap;

    for (;;) {
      const v = await read();
      // A Cancel while the read was in flight ends the step without another wait.
      if (v === null || this.cancelled) return false;

      if (v.kind === 'reached') {
        this.patch(key, { state: 'ok', detail: v.detail });
        return true;
      }
      if (v.kind === 'failed') {
        this.patch(key, { state: 'failed', detail: v.reason });
        return false;
      }
      if (Date.now() >= deadline) {
        this.patch(key, { state: 'failed', detail: late(v.detail) });
        return false;
      }
      this.patch(key, { detail: `${waiting} ${v.detail}` });

      await firstValueFrom(timer(every).pipe(takeUntil(this.stopped)), { defaultValue: undefined });
      if (this.cancelled) return false;
    }
  }

  /**
   * Sends one step through the proxy and records what came back. Resolves to the id the answer
   * carries when `readId`, to `''` for any other success, and to null when the run must stop.
   */
  async send(
    key: StepKey,
    operation: ApiOperation,
    run: string,
    identity: Identity,
    body: string,
    path: Record<string, string> = {},
    readId = false,
  ): Promise<string | null> {
    // Once cancelled only the cancel is still sent from here: it undoes an order already placed.
    if (this.cancelled && key !== 'cancel') return null;

    const correlationId = stepCorrelationId(run, key);
    const url = buildUrl(operation.url, path, {});
    this.patch(key, { state: 'running', correlationId, request: `${operation.method} ${url}` });

    const result = await this.exchange(key, operation.method, url, body, identity, correlationId);
    if (result === null) return null;

    const ok = result.status >= 200 && result.status < 300;
    const id = ok && readId ? idFrom(result.body) : null;
    if (!ok || (readId && id === null)) {
      const detail = ok
        ? $localize`Answered ${result.status}:status:, but not with the id the next steps need.`
        : $localize`Answered ${result.status}:status:.`;
      this.patch(key, { state: 'failed', status: result.status, body: result.body, detail });
      return null;
    }

    this.patch(key, {
      state: 'ok',
      status: result.status,
      body: result.body,
      detail: id
        ? $localize`Answered ${result.status}:status: with id ${id}:id:.`
        : $localize`Answered ${result.status}:status:.`,
    });
    return id ?? '';
  }

  /**
   * A `GET`-shaped read through the proxy that belongs to no step, as a strip's: the platform's answer, or null where the
   * read failed or went unanswered for a poll interval, so a hung read holds a poll up by one interval at most.
   */
  async read(method: string, url: string, identity: Identity, correlationId: string): Promise<ProxyResult | null> {
    try {
      return await firstValueFrom(
        this.host.proxy({ method, url, headers: {}, body: null, identity, correlationId }).pipe(timeout(DRAIN_POLL_MS)),
      );
    } catch {
      return null;
    }
  }

  /**
   * One request through the proxy, after reading the token clock. Resolves to the platform's answer, or to null once a
   * failure that left no answer has been recorded on the step. `sentBefore` is a step that has already sent under this
   * correlation id, whose trace a later unsent call does not take away.
   */
  async exchange(
    key: string,
    method: string,
    url: string,
    body: string,
    identity: Identity,
    correlationId: string,
    sentBefore = false,
  ): Promise<Responded | null> {
    // Said only once the call has gone out: a grant Keycloak refused or never answered minted nothing.
    const regrant = await this.regrant(identity);
    const traced = sentBefore ? correlationId : null;

    let result: ProxyResult;
    try {
      result = await firstValueFrom(
        this.host.proxy({
          method,
          url,
          headers: {},
          body: body.trim() ? body : null,
          identity,
          correlationId,
        }),
      );
    } catch (e: unknown) {
      // A watch's earlier read left its status, body and any mint on the step; this call has none of them.
      this.patch(key, {
        state: 'failed',
        correlationId: traced,
        status: null,
        body: null,
        regrant: null,
        detail: describe(e),
      });
      return null;
    }

    switch (result.outcome) {
      case 'tokenRejected':
        // This call never left the console, so only calls already sent under the id are traceable.
        this.patch(key, {
          state: 'failed',
          correlationId: traced,
          status: result.status,
          body: result.body,
          regrant: null,
          detail: sentBefore
            ? $localize`Keycloak refused ${identity.username}:user:: ${result.status}:status:. This call was not sent.`
            : $localize`Keycloak refused ${identity.username}:user:: ${result.status}:status:. Nothing was sent.`,
        });
        return null;
      case 'unreached':
        this.patch(key, {
          state: 'failed',
          correlationId: result.sent ? result.correlationId : traced,
          status: null,
          body: null,
          detail: $localize`No answer from the platform: ${result.error}:error:`,
          regrant: result.sent ? regrant : null,
        });
        return null;
    }

    this.sentThisRun = true;
    // The note is about the call the step last made, so a call that minted nothing clears an earlier one's.
    this.patch(key, { regrant });
    return result;
  }

  /**
   * What the step says when the call about to go mints a new token: the host stops reusing one at its
   * `TokenService.RenewsAt`, and one missing after this run has sent has expired. Null when the held token is reused,
   * and when the clock does not answer, since the call then proceeds as it would have.
   */
  private async regrant(identity: Identity): Promise<string | null> {
    let clock: TokenClockView;
    try {
      clock = await firstValueFrom(this.host.tokenClock(identity));
    } catch {
      return null;
    }
    if (clock.held && clock.renewsAt && Date.now() >= Date.parse(clock.renewsAt)) {
      return $localize`The token held for ${identity.username}:user: was due to renew at ${clock.renewsAt}:renewsAt:, so the host minted a new one for this call.`;
    }
    if (!clock.held && this.sentThisRun) {
      return $localize`The token for ${identity.username}:user: had expired, so the host minted a new one for this call.`;
    }
    return null;
  }
}

/** A problem's `detail`/`title`, else the error's message. */
export function describe(e: unknown): string {
  const err = e as { error?: { detail?: string; title?: string }; message?: string } | null;
  return err?.error?.detail ?? err?.error?.title ?? err?.message ?? $localize`The host did not answer.`;
}
