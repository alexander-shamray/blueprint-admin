import { DestroyRef, Directive, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Subject, catchError, defer, finalize, switchMap } from 'rxjs';
import { HostClient } from '../../../core/host/host-client';
import { TraceView } from '../../../core/host/host-types';
import { widgetSession } from '../../../workspace/widget-session-store';
import { TraceFollow } from '../trace-follow';
import { TraceDiff, TraceHistory, diffTimelines } from '../trace-history';

/** The windows the select offers. The host accepts anything from 1m to 24h; these are the useful ones. */
export const WINDOWS = ['15m', '1h', '6h', '24h'] as const;

/**
 * What every widget that reads one correlation id's timeline shares: which id and window it reads, when it reads, and
 * what it keeps on screen meanwhile. Config: `correlationId` and `window` to start with, and `follow`, which re-points
 * the widget at the last Trace link (`TraceFollow`). The id last read and the window chosen are session state
 * (widget-workspace spec §4.2). It reads when asked and never polls.
 */
@Directive()
export abstract class TraceLoad {
  private readonly host = inject(HostClient);
  protected readonly destroyRef = inject(DestroyRef);
  private readonly history = inject(TraceHistory);
  private readonly follow = inject(TraceFollow);

  readonly config = input<Record<string, unknown>>({});

  readonly windows = WINDOWS;
  readonly view = signal<TraceView | null>(null);
  /** What moved since this session's previous fetch of the id on screen; null on its first fetch. */
  readonly diff = signal<TraceDiff | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly correlationId = signal('');
  /** The window the operator chose, or '' while they have not: session state, over the configured one. */
  readonly window = widgetSession('window', '');
  readonly shownWindow = computed(() => this.window() || this.configuredWindow());

  /** The id last read, whatever asked for it, kept for the tab so a re-created widget reads it again. */
  private readonly traced = widgetSession('traced', '');

  private readonly configuredId = computed(() => {
    const id = this.config()['correlationId'];
    return typeof id === 'string' ? id.trim() : '';
  });
  private readonly configuredWindow = computed(() => {
    const w = this.config()['window'];
    return WINDOWS.find((x) => x === w) ?? WINDOWS[0];
  });
  readonly following = computed(() => this.config()['follow'] === true);

  /** Whether the address named an id when the widget appeared, which outranks the kept and the configured one. */
  protected readonly addressed: boolean = false;

  /** Every load request, whatever asked for it; the latest wins. */
  private readonly loads = new Subject<string>();

  constructor() {
    this.readLoads();
    this.startFromConfig();
    this.followLinks();
  }

  private readLoads(): void {
    // switchMap, not a re-entrancy guard: a second id arriving while the first read is out must abandon that read and
    // load the new one. Dropping it would leave the widget naming an id whose timeline is never fetched.
    this.loads
      .pipe(
        switchMap((id) =>
          defer(() => {
            this.loading.set(true);
            this.traced.set(id);

            // Cleared before the read, not after it: an error or a timeline of the previous id would otherwise sit
            // under the new one while its read is out. A reload of the id already on screen keeps its last good
            // timeline, as the Broker screen does.
            this.error.set(null);
            if (this.view()?.correlationId !== id) {
              this.view.set(null);
              this.diff.set(null);
            }

            return this.host.trace(id, this.shownWindow());
          }).pipe(
            catchError((e: unknown) => {
              this.error.set(this.describeError(e));
              return EMPTY;
            }),
            // Runs on cancellation too, before the next read's defer sets it again.
            finalize(() => this.loading.set(false)),
          ),
        ),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((view) => {
        // A Grafana that did not answer arrives as a successful response carrying reachable:false. From the operator's
        // seat that is a thrown HTTP failure, so it is shown the same way: as an error over what is on screen.
        if (!view.reachable) {
          this.error.set(view.error ?? $localize`The trace could not be built.`);
          return;
        }

        // Only a reachable answer is history: an outage is not a timeline that lost every event.
        const current = { fetchedAt: new Date(), view };
        const previous = this.history.record(view, current.fetchedAt);
        this.diff.set(previous ? diffTimelines(previous, current) : null);
        this.view.set(view);
      });
  }

  private startFromConfig(): void {
    // The config arrives after the constructor, so the first load waits for this effect. A configured id changed later
    // (the settings editor, a preset) is read when it appears.
    let seen: string | undefined;
    effect(() => {
      const configured = this.configuredId();
      const first = seen === undefined;
      const changed = !first && configured !== seen;
      seen = configured;
      if (this.addressed) return;
      if (first) {
        const id = untracked(() => this.traced()) || configured;
        if (id) untracked(() => this.trace(id));
      } else if (changed && configured) {
        untracked(() => this.trace(configured));
      }
    });

    // A window the config comes to name later outranks the one the operator chose before it, as a configured operation
    // does in the API widget. The next read uses it; the id on screen is not fetched again for a window alone.
    let seenWindow: string | undefined;
    effect(() => {
      const configured = this.configuredWindow();
      const changed = seenWindow !== undefined && configured !== seenWindow;
      seenWindow = configured;
      if (changed) untracked(() => this.window.set(''));
    });
  }

  private followLinks(): void {
    // A link pointed at the followers after this widget appeared; one made before is not replayed into it.
    let handled = this.follow.pointed()?.n ?? 0;
    effect((onCleanup) => {
      if (!this.following()) return;
      onCleanup(this.follow.follow(this.destroyRef));
    });
    effect(() => {
      const pointed = this.follow.pointed();
      if (pointed && pointed.n > handled) {
        handled = pointed.n;
        if (untracked(() => this.following())) untracked(() => this.go(pointed.id));
      }
    });
  }

  /** Puts `id` in the box and reads its timeline. */
  protected trace(id: string): void {
    this.correlationId.set(id);
    this.loads.next(id);
  }

  /** Shows the id an operator typed or a link pointed at; a widget whose address can name its id overrides this. */
  protected go(id: string): void {
    this.trace(id);
  }

  submit(): void {
    const id = this.correlationId().trim();
    if (id !== '') this.go(id);
  }

  /** Whether there is anything to reload: a timeline on screen, or an id typed into the input. */
  canReload(): boolean {
    return this.view() !== null || this.correlationId().trim() !== '';
  }

  /** Reads the id already on screen again, for when the window changes or the platform has moved on. */
  reload(): void {
    const id = this.view()?.correlationId ?? this.correlationId().trim();
    if (id !== '') this.loads.next(id);
  }

  /** Reads the id last asked for again, whatever has been typed since; nothing when none was. */
  readAgain(): void {
    const id = this.traced();
    if (id !== '') this.loads.next(id);
  }

  /** Prefers a problem-detail body's `detail`/`title`, else the HttpErrorResponse's own `message`. */
  private describeError(e: unknown): string {
    const err = e as { error?: { detail?: string; title?: string }; message?: string } | null;
    return err?.error?.detail ?? err?.error?.title ?? err?.message ?? $localize`The host did not answer.`;
  }
}
