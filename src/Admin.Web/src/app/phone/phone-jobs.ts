import { Component, DestroyRef, computed, inject, linkedSignal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { HostClient } from '../core/host/host-client';
import { JobSummary } from '../core/host/host-types';
import { OutputPane } from '../shared/output-pane/output-pane';
import { PolledFeed, TabVisibility } from '../workspace/polled-feed';

/** A list held in the host's memory, so a tick starts no program. */
export const JOBS_REFRESH_MS = 5000;

/**
 * The running jobs and one job's output (spec §8). One stream at a time: a stack has jobs that never end, such as a log
 * follow, and each open stream holds a connection.
 */
@Component({
  selector: 'app-phone-jobs',
  imports: [OutputPane],
  template: `
    @if (feed.error(); as e) {
      <p class="error" role="alert" i18n>The host did not answer: {{ e }}</p>
    }
    @if (feed.value()) {
      @if (listed().length === 0) {
        <p class="muted" i18n>No job is running.</p>
      } @else {
        <ul class="jobs">
          @for (job of listed(); track job.id) {
            <li>
              <button type="button" [attr.aria-pressed]="job.id === shown()" (click)="shown.set(job.id)">
                <code>{{ job.commandLine }}</code>&ngsp;
                @if (job.state === 'Running') {
                  <span i18n="a job's state">running</span>
                } @else {
                  <span i18n="a job's exit code">exited {{ job.exitCode }}</span>
                }
              </button>
            </li>
          }
        </ul>
        <app-output-pane [jobId]="followed()" />
      }
    } @else if (!feed.error()) {
      <p class="muted" i18n>Loading…</p>
    }
  `,
})
export class PhoneJobs {
  private readonly host = inject(HostClient);
  private readonly tab = inject(TabVisibility);
  private readonly visible = toSignal(this.tab.visible$, { requireSync: true });

  readonly feed = new PolledFeed(() => this.host.jobs(), JOBS_REFRESH_MS, this.tab.visible$, inject(DestroyRef));

  private readonly newestFirst = computed(() =>
    [...(this.feed.value() ?? [])].sort((a, b) => b.startedAt.localeCompare(a.startedAt)),
  );

  /** The job on screen: the newest running one, kept once it ends, since how it ended is what the operator looks for. */
  readonly shown = linkedSignal<JobSummary[], string | null>({
    source: this.newestFirst,
    computation: (jobs, previous) =>
      jobs.find((j) => j.id === previous?.value)?.id ?? jobs.find((j) => j.state === 'Running')?.id ?? null,
  });

  readonly listed = computed(() => this.newestFirst().filter((j) => j.state === 'Running' || j.id === this.shown()));

  /** Nothing while the page is hidden, which closes the stream; showing it again replays the job's output. */
  readonly followed = computed(() => (this.visible() ? this.shown() : null));

  constructor() {
    this.feed.attach();
  }
}
