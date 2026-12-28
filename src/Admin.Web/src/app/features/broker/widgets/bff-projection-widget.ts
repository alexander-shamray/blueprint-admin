import { Component, DestroyRef, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HostClient } from '../../../core/host/host-client';
import { JobSummary } from '../../../core/host/host-types';
import { OutputPane } from '../../../shared/output-pane/output-pane';
import { widgetSession } from '../../../workspace/widget-session-store';
import { BrokerFeed, describeError } from '../broker-feed';

/**
 * The BFF order projection (widget-workspace spec §5.2): the backend tool's limits, the depth of every queue it sends
 * to, Repair, and Rebuild behind its typed confirmation. The confirmation lives here and is empty on every render (§4.2);
 * the job being shown is kept for the widget, so leaving the page and coming back finds its output.
 */
@Component({
  selector: 'app-bff-projection-widget',
  imports: [FormsModule, OutputPane],
  template: `
    @if (feed.projectionPlan(); as p) {
      <section class="projection">
        <p>
          <ng-container i18n>The buyer's order list is built from the events on</ng-container>&ngsp;
          @for (queue of p.queues; track queue; let last = $last) {
            <code>{{ queue }}</code>{{ last ? '.' : ',' }}
          }
          @if (depths(); as all) {
            <span class="depth" role="status" [class.drained]="drained()">
              @for (d of all; track d.name) {
                @if (d.messages === 0) {
                  <ng-container i18n>[drained] {{ d.name }} is empty.</ng-container>
                } @else {
                  @if (d.messages === null) {
                    <ng-container i18n>[waiting] {{ d.name }} holds some messages.</ng-container>
                  } @else {
                    <ng-container i18n
                      >[waiting] {{ d.name }} holds
                      {d.messages, plural, =1 {1 message} other {{{ d.messages }} messages}}.</ng-container
                    >
                  }
                }
                &ngsp;
              }
            </span>
          }
        </p>
        <ul class="limits">
          @for (limit of p.limits; track limit) {
            <li>{{ limit }}</li>
          }
        </ul>
        <div class="projection-actions">
          <button
            class="repair"
            (click)="repair()"
            i18n-title
            title="Send what the BFF's inbox has not recorded; nothing is deleted"
            i18n
            >Repair</button
          >
          <span class="rebuild-box">
            <input
              [attr.aria-label]="rebuildLabel(p.rebuildConfirm)"
              i18n-placeholder
              placeholder="type: {{ p.rebuildConfirm }}"
              [ngModel]="confirmText()"
              (ngModelChange)="confirmText.set($event)"
            />
            <button
              class="rebuild"
              [disabled]="!canRebuild()"
              (click)="rebuild()"
              i18n-title
              title="Stop the BFF, delete its order projection, replay the outbox window, start the BFF again"
              i18n
              >Rebuild</button
            >
          </span>
        </div>
        @if (error(); as e) {
          <p class="error" role="alert" i18n>The host did not answer: {{ e }}</p>
        }
        @if (jobId(); as id) {
          <app-output-pane [jobId]="id" (exited)="ended()" (failed)="ended()" />
        }
      </section>
    } @else if (feed.projectionPlan() === null) {
      <p class="empty" i18n>The host did not give the projection tool's plan.</p>
    }
  `,
  styleUrl: './broker-widgets.css',
  preserveWhitespaces: true,
})
export class BffProjectionWidget {
  private readonly host = inject(HostClient);
  readonly feed = inject(BrokerFeed);

  /** The rebuild box's accessible name, with the word to type in it. */
  rebuildLabel = (word: string): string => $localize`Type ${word}:word: to confirm a rebuild`;

  /** The typed confirmation: never kept, so a re-created widget starts with it empty (§4.2). */
  readonly confirmText = signal('');
  readonly jobId = widgetSession<string | null>('jobId', null);
  readonly error = signal<string | null>(null);

  readonly canRebuild = computed(() => {
    const confirm = this.feed.projectionPlan()?.rebuildConfirm;
    return confirm !== undefined && this.confirmText() === confirm;
  });

  /**
   * The plan's queues from the listing the Queues feed holds; null until every one is listed, so a missing queue never
   * leaves the others reading as drained.
   */
  readonly depths = computed(() => {
    const names = this.feed.projectionPlan()?.queues ?? [];
    const listed = this.feed.queues.value()?.queues ?? [];
    const found = names.flatMap((name) => listed.filter((q) => q.name === name));
    return found.length > 0 && found.length === names.length ? found : null;
  });

  readonly drained = computed(() => this.depths()?.every((d) => d.messages === 0) ?? false);

  /**
   * A run started here and not seen to end: while it goes the depths change, so the depth line follows them. A kept job
   * may still be running, so a re-created widget takes it to be until its output, read again, says it has ended.
   */
  private readonly running = signal(this.jobId() !== null);

  constructor() {
    this.feed.readMissingPlans();
    this.feed.queues.refresh();
    const destroyRef = inject(DestroyRef);
    effect((onCleanup) => {
      if (this.running()) onCleanup(this.feed.queues.attach(destroyRef));
    });
  }

  /** The run has ended, so read the queues again: otherwise the depth line keeps them as the run found them. */
  ended(): void {
    this.running.set(false);
    this.feed.readQueuesAgain();
  }

  /** The tool with no argument: sends what the BFF's inbox has not recorded and deletes nothing. */
  repair(): void {
    this.host
      .projectionRepair()
      .subscribe({ next: (job) => this.started(job), error: (e: unknown) => this.error.set(describeError(e)) });
  }

  /** The tool with `--reset` between a stop and a start of the BFF; only with the typed confirmation, which a refusal leaves in the box so a retry is not retyped. */
  rebuild(): void {
    if (!this.canRebuild()) return;
    this.host.projectionRebuild(this.confirmText()).subscribe({
      next: (job) => {
        this.confirmText.set('');
        this.started(job);
      },
      error: (e: unknown) => this.error.set(describeError(e)),
    });
  }

  /** Shows the new job's output and reads the queues now: the run's first effect on their depths is its stop. */
  private started(job: JobSummary): void {
    this.error.set(null);
    this.jobId.set(job.id);
    this.running.set(true);
    this.feed.readQueuesAgain();
  }
}
