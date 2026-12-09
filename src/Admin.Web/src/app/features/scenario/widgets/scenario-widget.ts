import { Component, DestroyRef, computed, effect, inject, input, untracked } from '@angular/core';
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
 * goes; leaving the page destroys this view and leaves the run going.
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
    this.runner.confirmations.update((all) => {
      const next = { ...all };
      if (value === null) delete next[cause.step];
      else next[cause.step] = value;
      return next;
    });
  }

  constructor() {
    // A request this view never acted on would otherwise start a run on the next visit, unasked.
    inject(DestroyRef).onDestroy(() => this.launcher.take());
    this.runner.load();
    // The palette's "Run" waits for the catalog and a user, as the button does; one asked for during a run is dropped
    // rather than queued behind it, so a second keystroke never orders twice.
    effect(() => {
      if (!this.launcher.pending()) return;
      const running = this.runner.running();
      const canRun = this.runner.canRun();
      untracked(() => {
        // This view is here to take the request, so it waits for the catalog and a user however long they take,
        // whether it asked before the view was created or while it was open, rather than lapsing.
        this.launcher.hold();
        if (running) this.launcher.take();
        else if (canRun && this.launcher.take()) void this.runner.run();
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
