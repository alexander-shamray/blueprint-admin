import { Component, computed, inject, input } from '@angular/core';
import { shows, stringList } from '../../../workspace/widget-config';
import { StackFeed } from '../stack-feed';

/** The golden-signal strip (spec §5.8): every dashboard panel, the held prices in a view of their own, polled each 15 seconds. */
@Component({
  selector: 'app-golden-signals-widget',
  template: `
    <section class="signals" i18n-aria-label aria-label="Golden signals">
      @if (feed.health.error(); as e) {
        <p class="error" i18n>The host did not answer for the golden signals: {{ e }}</p>
      }
      @if (feed.health.value(); as h) {
        @if (!h.reachable) {
          <p class="error" i18n>Golden signals unavailable: {{ h.error }}</p>
        } @else if (h.services.length === 0) {
          <p class="signals-empty" i18n>No requests recorded yet.</p>
        } @else {
          <table class="signals">
            <thead>
              <tr>
                <th i18n>Service</th><th i18n>Requests (req/s)</th><th i18n>Error share</th><th i18n>Latency p99</th>
                <th i18n>422 (req/s)</th><th i18n>401 (req/s)</th><th i18n>Command p95</th><th i18n>Query p95</th>
              </tr>
            </thead>
            <tbody>
              @for (svc of services(); track svc.service) {
                <tr>
                  <td>{{ svc.service }}</td>
                  <td>{{ rate(svc.requestRate) }}</td>
                  <td>{{ ratio(svc.errorRatio) }}</td>
                  <td>{{ duration(svc.latencyP99Seconds) }}</td>
                  <td>{{ rate(svc.domainRefusalRate) }}</td>
                  <td>{{ rate(svc.unauthorisedRate) }}</td>
                  <td>{{ duration(svc.commandP95Seconds) }}</td>
                  <td>{{ duration(svc.queryP95Seconds) }}</td>
                </tr>
              }
            </tbody>
          </table>
        }
      } @else if (!feed.health.error()) {
        <p class="loading" i18n>Loading…</p>
      }
    </section>
    @if (feed.health.value(); as h) {
      @if (h.reachable) {
        <section class="held-prices" i18n-aria-label aria-label="Held prices">
          <h3 i18n>Held prices, last hour</h3>
          @if (h.heldPrices.outcomes.length === 0 && h.heldPrices.answerP95Seconds === null) {
            <p class="signals-empty" i18n>No held prices recorded.</p>
          } @else {
            <table class="price-holds">
              <thead>
                <tr>
                  <th i18n>Hold ended or went on</th>
                  <th i18n>Count</th>
                </tr>
              </thead>
              <tbody>
                @for (hold of h.heldPrices.outcomes; track hold.outcome) {
                  <tr>
                    <td>{{ hold.outcome }}</td>
                    <td>{{ count(hold.count) }}</td>
                  </tr>
                }
              </tbody>
            </table>
            <p class="price-answer" i18n
              >Time to answer a new price, p95: {{ seconds(h.heldPrices.answerP95Seconds) }}</p
            >
          }
        </section>
      }
    }
  `,
  styleUrl: './stack-widgets.css',
  preserveWhitespaces: true,
})
export class GoldenSignalsWidget {
  readonly feed = inject(StackFeed);
  readonly config = input<Record<string, unknown>>({});

  /** The services `config.services` names, or every one when it names none. */
  readonly services = computed(() => {
    const shown = stringList(this.config()['services']);
    return (this.feed.health.value()?.services ?? []).filter((s) => shows(shown, s.service));
  });

  constructor() {
    this.feed.health.attach();
  }

  /**
   * A rate, a share and a duration as the strip's cells print them; a rate's unit is in its column header, a share
   * and a duration carry theirs in the cell, and absent is a dash, not a zero. A rate keeps two significant figures,
   * because one refusal in a 5-minute window is a few thousandths per second and fixed places would print it as a zero.
   */
  rate(value: number | null): string {
    return value === null ? '—' : String(Number(value.toPrecision(2)));
  }

  ratio(value: number | null): string {
    return value === null ? '—' : `${(value * 100).toFixed(1)} %`;
  }

  /** A count over a window, which Prometheus extrapolates to a fraction. */
  count(value: number | null): string {
    return value === null ? '—' : String(Math.round(value));
  }

  /** In seconds, as the dashboard's panel is: a customer takes far longer than a request. */
  seconds(value: number | null): string {
    return value === null ? '—' : `${Number(value.toPrecision(3))} s`;
  }

  duration(seconds: number | null): string {
    return seconds === null ? '—' : `${Math.round(seconds * 1000)} ms`;
  }
}
