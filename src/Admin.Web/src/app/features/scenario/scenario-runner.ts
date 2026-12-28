import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { ApiCatalogView, ApiOperation, Identity, ManifestProcess } from '../../core/host/host-types';
import { IdentityState } from '../../core/identity/identity-state';
import { RunningWork } from '../../workspace/running-work';
import { UUID } from '../api/api-client';
import { buildUrl, withFreshCommandId } from '../api/request-builder';
import { hasField, hasShippingPostalCode, withField, withProductId, withShippingPostalCode } from './scenario-bodies';
import { ScenarioCalls, describe } from './scenario-calls';
import { TraceRead, buildExport } from './scenario-export';
import { checkThumbnail, uploadImage } from './scenario-image';
import { ScenarioLease } from './scenario-lease';
import { ScenarioLibrary } from './scenario-library';
import { RunnableScenario } from './scenario-manifest';
import { ManifestScenarioRun } from './scenario-manifest-run';
import { packOrder } from './scenario-packing';
import { SCRIPTS, ScenarioOperations, Script, ScriptKey, StepKey, stepCorrelationId } from './scenario-run';
import { sagaStrip } from './scenario-saga';
import { isAlreadyShipped } from './scenario-verdicts';
import { ScenarioWaits } from './scenario-waits';

/**
 * run-locally.md's "Call the APIs" as a run (spec §12, phase 6), in one of the scripts `SCRIPTS`
 * holds: an order watched to delivered, to cancelled, or to the saga's refusal of it for a cause
 * run-locally.md names (a declined amount, no stock). The platform calls go
 * through `POST /api/proxy` as the API screen's calls do, each step with its own correlation id so
 * each has its own trace; the drain reads `GET /api/broker/queues` and has none. A watch reads the
 * BFF's order read with the drain's interval and cap. The first step that does not succeed ends the
 * run: every later one needs what it would have produced.
 *
 * The run is running work (widget-workspace spec §4.2, §4.4): it lives here, at the root, and not in a screen, so
 * leaving the page that shows it neither stops nor loses it. Besides a step that fails, only Cancel, a host that stops
 * answering, or a page reload ends a run. Every Scenario and Saga strip widget is a view of this one run.
 */
@Injectable({ providedIn: 'root' })
export class ScenarioRunner {
  private readonly host = inject(HostClient);
  private readonly uuid = inject(UUID);
  private readonly calls = new ScenarioCalls(this.host);
  private readonly waits = new ScenarioWaits(this.calls);
  private readonly lease = new ScenarioLease(this.calls);
  private readonly manifestRun = new ManifestScenarioRun(this.calls, this.waits, () => this.uuid());

  /** Set while Cancel is going, so a second press does nothing and the button says so. */
  readonly cancelling = signal(false);

  readonly identity = inject(IdentityState);
  private readonly library = new ScenarioLibrary(this.host);
  /** The adopter's manifest as the host read it, whose scenarios the library lists after the platform's scripts (§6.2). */
  readonly manifest = this.library.manifest;
  /** The library: the platform's scripts, then the manifest's scenarios, a refused one with its failures (§6.2). */
  readonly scripts = this.library.entries;
  readonly script = this.library.script;
  readonly scenario = this.library.scenario;
  readonly intro = computed(() => this.scenario()?.intro ?? this.library.platformScript()?.intro ?? '');
  readonly catalog = signal<ApiCatalogView | null>(null);
  readonly runbooks = this.library.runbooks;
  readonly causes = this.library.causes;
  /**
   * Counts the picks and the runs. A cause's confirmation answers one Run of one choice, so each view that holds one
   * forgets it when this moves (§6.2).
   */
  readonly asks = signal(0);
  /** The manifest's processes keyed by an order, which each of a run's order reads reads too. */
  readonly processes = signal<ManifestProcess[]>([]);
  readonly error = signal<string | null>(null);
  readonly steps = this.calls.steps;
  readonly running = signal(false);
  readonly runId = signal<string | null>(null);
  readonly projection = this.waits.projection;

  readonly strip = computed(() => sagaStrip(this.waits.sagaReads()));
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  /** True once a run has ended, so there is a finished run to write up. */
  readonly finished = signal(false);
  private exportedScript = 'deliver';
  /** The manifest scenario the last run took, for the export; null when it was a platform script. */
  private exportedScenario: RunnableScenario | null = null;
  private exportedUser = '';
  /** The transcript's highest sequence when the run began, so the export carries the run's lines and not the session's; null where it could not be read. */
  private transcriptAfter: number | null = null;
  /** The realm user picked here; empty until one is, when the API screen's user is the default. */
  readonly username = signal('');

  readonly resolved = computed(() => {
    const view = this.catalog();
    return view
      ? this.library.resolve(
          view,
          this.identity.users().map((u) => u.username),
        )
      : null;
  });

  /** Who the run sends as: a realm user, since publishing, ordering and cancelling each need a permission. */
  readonly runAs = computed(() => {
    if (this.username()) return this.username();
    const c = this.identity.choice();
    return c.kind === 'user' ? c.username : (this.identity.users()[0]?.username ?? '');
  });

  /** What Run will change in the stack and for how long; empty for a script that changes nothing. */
  readonly leaseNote = computed(() => {
    const script = this.library.platformScript();
    return script ? this.lease.note(script) : '';
  });

  /** Whether Run can start, short of the causes' confirmations, which each view holds for itself. */
  readonly canRun = computed(() => !this.running() && this.resolved()?.operations != null && this.runAs() !== '');

  /** One line for the polite live region, so a screen reader hears each step start and the run end. */
  readonly announcement = computed(() => {
    const steps = this.steps();
    const running = steps.find((s) => s.state === 'running');
    if (running) return $localize`${running.title}:title:: running`;
    const failed = steps.find((s) => s.state === 'failed');
    if (failed) return $localize`Run stopped: ${failed.title}:title: failed. ${failed.detail}:detail:`;
    return steps.every((s) => s.state === 'ok') ? $localize`Run complete: every step succeeded.` : '';
  });

  constructor() {
    // The shell's indicator says a run is going while no page shows it (§4.3): a run nobody can see is one they forget
    // while it holds a lease.
    inject(RunningWork).report('scenario', () => {
      if (!this.running()) return null;
      const steps = this.steps();
      const at = steps.findIndex((s) => s.state === 'running');
      return {
        text:
          at < 0
            ? $localize`Scenario: running`
            : $localize`Scenario: step ${at + 1}:step:/${steps.length}:steps: running`,
        link: '/scenario',
      };
    });
  }

  /**
   * What a view needs before Run: the realm users, the operation catalog and the host's lease table, read again each
   * time a view opens, as the screen did.
   */
  load(): void {
    this.identity.load();
    this.host.operations().subscribe({
      next: (view) => this.catalog.set(view),
      error: (e: unknown) => this.error.set(describe(e)),
    });
    // The note before Run names what a script's lease will change; without the table it is left out, not guessed.
    this.host.lease().subscribe({
      next: (state) => this.lease.changes.set(state.changes),
      error: () => this.lease.changes.set([]),
    });
    // The processes a run's order keys (adopter manifest design §6.1); with none, or no answer, the strip is absent.
    this.host.manifest().subscribe({
      next: (view) => {
        this.library.setManifest(view);
        this.processes.set(view.processes.filter((p) => p.key === 'order'));
      },
      error: () => {
        this.library.setManifest(null);
        this.processes.set([]);
      },
    });
  }

  /**
   * The finished run as one Markdown file (spec §5.13): the page writes it from what it holds and reads the rest (the
   * transcript, each step's trace, the queues now) from the host, then the host's scrubber has the last word before the
   * download. Nothing is stored or posted anywhere.
   */
  async export(): Promise<void> {
    const run = this.runId();
    if (!run || this.running() || this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      // Everything the report says of the run is read before the first await: Run stays enabled while exporting, and a run
      // started meanwhile resets these fields.
      const steps = this.steps();
      const scenario = this.exportedScenario;
      const title = scenario ? this.library.titleOf(scenario.key) : SCRIPTS[this.exportedScript as ScriptKey].title;
      const username = this.exportedUser;
      const strip = this.strip();
      const queuesBefore = this.waits.queuesBefore;
      const transcriptAfter = this.transcriptAfter;
      const ids = [...new Set(steps.flatMap((s) => (s.correlationId ? [s.correlationId] : [])))];
      const [transcript, queuesAfter, ...traces] = await Promise.all([
        firstValueFrom(this.host.transcriptScript(transcriptAfter ?? undefined)).catch(() => null),
        firstValueFrom(this.host.brokerQueues()).catch(() => null),
        ...ids.map((id) => firstValueFrom(this.host.trace(id)).catch((e: unknown): TraceRead => describe(e))),
      ]);
      const read: Record<string, TraceRead> = {};
      ids.forEach((id, i) => (read[id] = traces[i]));
      const markdown = buildExport({
        title,
        run,
        username,
        exportedAt: new Date().toISOString(),
        steps,
        strip,
        transcript,
        transcriptScope: transcriptAfter === null ? 'session' : 'run',
        traces: read,
        queuesBefore,
        queuesAfter,
        scenario: scenario
          ? {
              owner: scenario.owner,
              savesOrder: scenario.steps.some((s) => s.kind === 'call' && 'order' in (s.save ?? {})),
            }
          : undefined,
      });
      const scrubbed = await firstValueFrom(this.host.scenarioExport(markdown));
      this.download(`scenario-${run}.md`, scrubbed);
    } catch (e: unknown) {
      this.exportError.set(describe(e));
    } finally {
      this.exporting.set(false);
    }
  }

  /** The highest sequence the transcript holds now; the entries after it are this run's. Null where the host would not say. */
  private async transcriptMark(): Promise<number | null> {
    try {
      const view = await firstValueFrom(this.host.transcript());
      return view.entries.reduce((high, e) => Math.max(high, e.sequence), 0);
    } catch {
      return null;
    }
  }

  private download(name: string, text: string): void {
    const url = URL.createObjectURL(new Blob([text], { type: 'text/markdown;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    URL.revokeObjectURL(url);
  }

  /** A script picked between runs shows its own steps; the last run's results go with the old one. */
  pick(script: string): void {
    if (this.running() || script === this.script()) return;
    this.script.set(script);
    this.asks.update((n) => n + 1);
    this.steps.set(this.library.stepsOf(script));
    this.runId.set(null);
    this.projection.set(null);
    this.waits.sagaReads.set([]);
    this.finished.set(false);
    this.exportError.set(null);
  }

  /**
   * The host caches the catalog, so a service started after it loaded is seen only on a reload; the
   * realm users are asked for again too, since a failed first load leaves nobody to run as.
   */
  reload(): void {
    this.identity.load();
    if ((this.manifest()?.scenarios.length ?? 0) > 0) this.library.loadRunbooks();
    this.host.reloadOperations().subscribe({
      next: (view) => {
        this.error.set(null);
        this.catalog.set(view);
      },
      error: (e: unknown) => this.error.set(describe(e)),
    });
  }

  async run(confirmations: Readonly<Record<string, string>> = {}): Promise<void> {
    const operations = this.resolved()?.operations;
    const username = this.runAs();
    if (!operations || !username || this.running()) return;

    const script = this.script();
    const scenario = this.scenario();
    this.asks.update((n) => n + 1);
    const run = this.uuid().slice(0, 8);
    const identity: Identity = { username, password: null };
    this.runId.set(run);
    this.error.set(null);
    this.running.set(true);
    this.cancelling.set(false);
    this.calls.begin();
    this.waits.begin();
    this.waits.processes = this.processes();
    this.lease.begin();
    this.finished.set(false);
    this.exportError.set(null);
    this.exportedScript = script;
    this.exportedScenario = scenario;
    this.exportedUser = username;
    this.transcriptAfter = await this.transcriptMark();
    this.steps.set(this.library.stepsOf(script));

    try {
      if (scenario) {
        const catalog = this.catalog();
        const resolved = operations as Record<string, ApiOperation>;
        await this.manifestRun.run({ scenario, operations: resolved, run, identity, confirmations, catalog });
      } else {
        await this.runSteps(SCRIPTS[script as ScriptKey], operations as ScenarioOperations, run, identity);
      }
    } finally {
      // Whatever ended the steps, a change to the stack is undone before the run is over: the `restore` step does not wait
      // for the steps before it to have succeeded, and Cancel does not stop it. A scenario's restores are its own steps.
      if (!scenario) await this.lease.restore(SCRIPTS[script as ScriptKey]);
      const why = this.calls.cancelled
        ? $localize`The run was cancelled.`
        : $localize`An earlier step did not succeed.`;
      this.steps.update((all) =>
        all.map((s) => {
          if (s.state === 'running') {
            return { ...s, state: 'failed', detail: this.calls.cancelled ? $localize`Cancelled.` : s.detail };
          }
          return s.state === 'pending' ? { ...s, state: 'skipped', detail: why } : s;
        }),
      );
      this.running.set(false);
      this.cancelling.set(false);
      this.finished.set(true);
    }
  }

  /**
   * Ends the run from the console: the polls stop, no step after the one in flight is sent, and the `restore` step still
   * runs, so a cancelled run leaves the stack as it found it (spec §5.3).
   */
  cancel(): void {
    if (!this.running() || this.cancelling()) return;
    this.cancelling.set(true);
    this.calls.cancel();
  }

  /** The script's steps in order, each carrying forward what it produced; the first that fails ends it. */
  private async runSteps(
    script: Script,
    operations: ScenarioOperations,
    run: string,
    identity: Identity,
  ): Promise<void> {
    let productId = '';
    let orderId = '';
    let imageKey = '';

    // The `restore` step is not in this loop: it runs after it, whatever happened in it (see `run`).
    for (const key of script.steps.filter((k) => k !== 'restore')) {
      switch (key) {
        case 'lease':
          if (!(await this.lease.take(script))) return;
          break;
        case 'carrier':
          if (!(await this.waits.carrierLog(script, operations, orderId))) return;
          break;
        case 'flagged':
          if (!(await this.waits.reviewFlag(script, orderId))) return;
          break;
        case 'mail':
          if (!(await this.waits.mailCount(script, orderId))) return;
          break;
        case 'reserved':
          if (!(await this.waits.reservation(operations.reservation!, run, identity, orderId))) return;
          break;
        case 'stop':
          if (!(await this.lease.takeLateChange(script))) return;
          break;
        case 'upload': {
          const uploaded = await uploadImage(this.calls, operations.image!, run, identity);
          if (uploaded === null) return;
          imageKey = uploaded;
          break;
        }
        case 'thumbnail':
          if (!(await checkThumbnail(this.calls, operations.product!, run, identity, productId))) return;
          break;
        case 'publish': {
          const fresh = withFreshCommandId(operations.publish!.exampleBody ?? '', this.uuid());
          // An unhappy branch's cause that is a price is set here and nowhere else.
          const priced = script.amount === undefined ? fresh : withField(fresh, 'amount', script.amount);
          // The key the upload returned, never a URL (run-locally.md, "Attach a product image by hand").
          const body = imageKey ? withField(priced, 'imageKey', imageKey) : priced;
          const id = await this.calls.send(key, operations.publish!, run, identity, body, {}, true);
          if (id === null) return;
          productId = id;
          break;
        }
        case 'drain':
          if (!(await this.waits.drain())) return;
          break;
        case 'stock': {
          const stock = operations.stock!;
          const onHand = script.onHand ?? 0;
          const path = { [stock.pathParameters[0]?.name ?? 'productId']: productId };
          const body = withField(stock.exampleBody ?? '', 'onHand', onHand);
          if ((await this.calls.send(key, stock, run, identity, body, path)) === null) return;
          this.calls.patch(key, {
            detail: hasField(body, 'onHand', onHand)
              ? $localize`Answered with the stock on hand set to ${onHand}:onHand:.`
              : $localize`Answered, but the example body has no onHand to set, so the stock is unchanged.`,
          });
          break;
        }
        case 'quote': {
          const body = withProductId(operations.quote!.exampleBody ?? '', productId);
          if ((await this.calls.send(key, operations.quote!, run, identity, body)) === null) return;
          break;
        }
        case 'order': {
          const placed = withFreshCommandId(operations.order!.exampleBody ?? '', this.uuid());
          const stocked = withProductId(placed, productId);
          // The carrier's outcome is scripted by the delivery postal code, set here and nowhere else.
          if (script.carrier) this.waits.carrierMarker = `scenario-${run}`;
          const body =
            script.postalCode === undefined
              ? stocked
              : withShippingPostalCode(stocked, script.postalCode, this.waits.carrierMarker || undefined);
          const id = await this.calls.send(key, operations.order!, run, identity, body, {}, true);
          if (id === null) return;
          if (script.postalCode !== undefined) {
            this.calls.patch(key, {
              detail: hasShippingPostalCode(body, script.postalCode)
                ? $localize`Answered with id ${id}:id:, to the delivery postal code ${script.postalCode}:code:.`
                : $localize`Answered with id ${id}:id:, but the example body has no shippingAddress to set, so the carrier takes its default.`,
            });
          }
          orderId = id;
          break;
        }
        case 'pack':
          if (!(await packOrder(this.calls, operations.claim!, operations.pack!, run, identity, orderId))) return;
          break;
        case 'late_cancel': {
          if (!(await this.lateCancel(operations.cancel!, run, identity, orderId))) return;
          break;
        }
        case 'cancel': {
          const cancel = operations.cancel!;
          const path = { [cancel.pathParameters[0]?.name ?? 'id']: orderId };
          const body = cancel.exampleBody ?? '';
          if ((await this.calls.send(key, cancel, run, identity, body, path)) === null) return;
          break;
        }
        default:
          if (!(await this.waits.watch(key, operations.read!, run, identity, orderId, operations.saga))) return;
      }
    }
  }

  /**
   * A cancel asked of an order that is already despatched, which the platform refuses: 422 `order.already_shipped`
   * (run-locally.md, "After despatch there is nothing to compensate"). The refusal is the pass; a cancel it accepted
   * is the failure, because it means the order was not despatched or that nothing refused it.
   */
  private async lateCancel(cancel: ApiOperation, run: string, identity: Identity, orderId: string): Promise<boolean> {
    if (this.calls.cancelled) return false;

    const key: StepKey = 'late_cancel';
    const correlationId = stepCorrelationId(run, key);
    const url = buildUrl(cancel.url, { [cancel.pathParameters[0]?.name ?? 'id']: orderId }, {});
    this.calls.patch(key, { state: 'running', correlationId, request: `${cancel.method} ${url}` });

    const result = await this.calls.exchange(
      key,
      cancel.method,
      url,
      cancel.exampleBody ?? '',
      identity,
      correlationId,
    );
    if (result === null) return false;

    const refused = isAlreadyShipped(result.status, result.body);
    this.calls.patch(key, {
      state: refused ? 'ok' : 'failed',
      status: result.status,
      body: result.body,
      detail: refused
        ? $localize`Refused with 422 order.already_shipped, as an order the carrier has collected is.`
        : result.status >= 200 && result.status < 300
          ? $localize`Answered ${result.status}:status:: the cancel was taken, so this order was not despatched.`
          : $localize`Answered ${result.status}:status:, not the 422 order.already_shipped a despatched order is refused with.`,
    });
    return refused;
  }
}
