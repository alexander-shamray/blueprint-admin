import { Component, DestroyRef, computed, effect, inject, input, linkedSignal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DrainedIndicator } from '../../../shared/drained-indicator/drained-indicator';
import { pretty } from '../../api/request-builder';
import { TraceLink } from '../../trace/trace-follow';
import { ScenarioLauncher } from '../scenario-launcher';
import { ScenarioCause } from '../scenario-manifest';
import { StepState } from '../scenario-calls';
import { ScenarioRunner } from '../scenario-runner';

/** Each state's word, because state is never carried by colour alone. */
const STATE_WORDS: Record<StepState, string> = {
  pending: $localize`[pending]`,
  running: $localize`[running]`,
  ok: $localize`[ok]`,
  failed: $localize`[failed]`,
  skipped: $localize`[not run]`,
};

/**
 * The Scenario widget (widget-workspace spec §5.2): the script, who it runs as, Run, Cancel and Export, and the run's
 * steps, as a view of the one `ScenarioRunner`. Two Scenario widgets show the same run, and Run is refused while it
 * goes; leaving the page destroys this view, with the confirmations typed in it, and leaves the run going.
 */
@Component({
  selector: 'app-scenario-widget',
  imports: [FormsModule, TraceLink, DrainedIndicator],
  templateUrl: './scenario-widget.html',
  styleUrl: './scenario-widget.css',
  preserveWhitespaces: true,
})
export class ScenarioWidget {
  readonly runner = inject(ScenarioRunner);
  private readonly launcher = inject(ScenarioLauncher);

  readonly config = input<Record<string, unknown>>({});

  /** The manifest's scenarios its checks refused, listed with their failures; none can be chosen (§6.2). */
  readonly refused = computed(() => this.runner.scripts().filter((s) => s.errors.length > 0));

  /**
   * What each cause's confirmation was answered with here, by step id. Held by the widget and nowhere else, so it is
   * empty on every render (widget-workspace spec §4.2), and forgotten on each pick and run.
   */
  readonly confirmations = linkedSignal<number, Record<string, string>>({
    source: () => this.runner.asks(),
    computation: () => ({}),
  });

  /** The runner's `canRun`, with every cause that takes a confirmation given the one its phase names. */
  readonly canRun = computed(
    () =>
      this.runner.canRun() &&
      this.runner.causes().every((c) => c.confirmWith === null || this.confirmations()[c.step] === c.confirmWith),
  );

  /** Whether something `canRun` rests on has not been read yet. */
  private readonly loading = computed(
    () =>
      this.runner.catalog() === null ||
      this.runner.identity.users().length === 0 ||
      (this.runner.scenario() !== null && this.runner.runbooks() === null),
  );

  /** The confirmation box's accessible name, with the word to type in it, as the Runbooks screen's. */
  typeLabel = (word: string | null): string => $localize`Type ${word}:word: to confirm the cause`;

  /** A `confirm` cause is confirmed by its box, which sends the word the host names for it. */
  confirmCause(cause: ScenarioCause, event: Event): void {
    const checked = (event.target as HTMLInputElement).checked;
    this.answer(cause, checked ? (cause.confirmWith ?? '') : null);
  }

  /** A cause that takes its runbook's name typed is confirmed once the text is that name. */
  typeCause(cause: ScenarioCause, text: string): void {
    this.answer(cause, text);
  }

  private answer(cause: ScenarioCause, value: string | null): void {
    this.confirmations.update((all) => {
      const next = { ...all };
      if (value === null) delete next[cause.step];
      else next[cause.step] = value;
      return next;
    });
  }

  run(): void {
    void this.runner.run(this.confirmations());
  }

  constructor() {
    // A request this view never acted on would otherwise start a run on the next visit, unasked.
    inject(DestroyRef).onDestroy(() => this.launcher.take());
    this.runner.load();
    // The palette's "Run" waits only while what Run rests on loads, and no longer than `LAUNCH_WINDOW_MS`: blocked once
    // loaded, it is dropped, so a box ticked or a script picked later starts nothing. One asked for during a run is
    // dropped rather than queued behind it, so a second keystroke never orders twice. The blocked drop waits for every
    // widget's effect to have run, since another one, with its own confirmations, may be able to take the request.
    effect(() => {
      if (!this.launcher.pending()) return;
      const running = this.runner.running();
      const canRun = this.canRun();
      const loading = this.loading();
      untracked(() => {
        if (canRun) {
          if (this.launcher.take()) this.run();
        } else if (running) this.launcher.take();
        else if (!loading) queueMicrotask(() => this.launcher.take());
      });
    });
  }

  stateWord(state: StepState): string {
    return STATE_WORDS[state];
  }

  prettyBody(body: string): string {
    return pretty(body);
  }
}
