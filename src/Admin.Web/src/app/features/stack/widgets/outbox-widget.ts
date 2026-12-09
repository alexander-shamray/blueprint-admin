import { Component, computed, inject, input } from '@angular/core';
import { shows, stringList } from '../../../workspace/widget-config';
import { StackFeed } from '../stack-feed';

/**
 * The outbox strip (spec §5.8): per service and lane, the oldest unprocessed row's age and the pending and abandoned
 * rows, and per service its consumers' delivery-lag p95, from the backend's outbox dashboard on its own 15-second poll.
 * Its services are whatever `service_name` the queries answer, so a service the console's tables do not list shows too.
 */
@Component({
  selector: 'app-outbox-widget',
  template: `
    <section class="outbox" i18n-aria-label aria-label="Outbox">
      @if (feed.outbox.error(); as e) {
        <p class="error" i18n>The host did not answer for the outbox: {{ e }}</p>
      }
      @if (feed.outbox.value(); as o) {
        @if (!o.reachable) {
          <p class="error" i18n>Outbox unavailable: {{ o.error }}</p>
        } @else if (o.services.length === 0) {
          <p class="outbox-empty" i18n>No service records an outbox yet.</p>
        } @else {
          <table class="outbox">
            <thead>
              <tr>
                <th i18n>Service</th><th i18n>Lane</th><th class="number" i18n>Oldest age</th>
                <th class="number" i18n>Pending</th><th class="number" i18n>Abandoned</th>
                <th class="number" i18n>Delivery lag p95</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.service + '/' + row.lane) {
                <tr>
                  @if (row.first) {
                    <td [attr.rowspan]="row.span">{{ row.service }}</td>
                  }
                  <td>{{ row.lane }}</td>
                  <td class="number">{{ age(row.oldestAgeSeconds) }}</td>
                  <td class="number">{{ count(row.pending) }}</td>
                  <td class="number" [class.abandoned]="(row.abandoned ?? 0) > 0">{{ count(row.abandoned) }}</td>
                  @if (row.first) {
                    <td class="number" [attr.rowspan]="row.span">{{ age(row.deliveryLagP95Seconds) }}</td>
                  }
                </tr>
              }
            </tbody>
          </table>
        }
      } @else if (!feed.outbox.error()) {
        <p class="loading" i18n>Loading the outbox…</p>
      }
    </section>
  `,
  styleUrl: './stack-widgets.css',
  preserveWhitespaces: true,
})
export class OutboxWidget {
  readonly feed = inject(StackFeed);
  readonly config = input<Record<string, unknown>>({});

  /**
   * One row per lane of each service `config.services` names, or of every one when it names none. A service with no
   * outbox series, a consumer's lag alone, is one row with a dash for its lane, so its delivery lag still shows.
   */
  readonly rows = computed(() => {
    const shown = stringList(this.config()['services']);
    return (this.feed.outbox.value()?.services ?? [])
      .filter((s) => shows(shown, s.service))
      .flatMap((s) => {
        const lanes =
          s.lanes.length > 0 ? s.lanes : [{ lane: '—', oldestAgeSeconds: null, pending: null, abandoned: null }];
        return lanes.map((lane, i) => ({
          ...lane,
          service: s.service,
          deliveryLagP95Seconds: s.deliveryLagP95Seconds,
          first: i === 0,
          span: lanes.length,
        }));
      });
  });

  constructor() {
    this.feed.outbox.attach();
  }

  /**
   * An age or a lag in the largest unit that keeps it readable: a stuck row is hours old and a healthy lag is
   * milliseconds. Absent is a dash, not a zero.
   */
  age(seconds: number | null): string {
    if (seconds === null) {
      return '—';
    }
    if (seconds < 1) {
      return `${Math.round(seconds * 1000)} ms`;
    }
    if (seconds < 60) {
      return `${Number(seconds.toPrecision(2))} s`;
    }
    if (seconds < 3600) {
      return `${Math.round(seconds / 60)} min`;
    }
    return `${(seconds / 3600).toFixed(1)} h`;
  }

  count(value: number | null): string {
    return value === null ? '—' : String(value);
  }
}
