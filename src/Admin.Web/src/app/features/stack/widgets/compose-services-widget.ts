import { Component, computed, inject, input } from '@angular/core';
import { shows, stringList } from '../../../workspace/widget-config';
import { StackFeed } from '../stack-feed';

/**
 * Compose's own view of each service (spec §5.3): `docker compose ps`, read with the stack, each row named by the
 * platform's or a loaded manifest's service it is (adopter manifest design §6).
 */
@Component({
  selector: 'app-compose-services-widget',
  template: `
    @if (feed.stack.error(); as e) {
      <p class="error" i18n>The host did not answer: {{ e }}</p>
    }
    @if (feed.stack.value(); as s) {
      @if (!s.backend.reachable) {
        <p class="error" i18n>Docker did not answer: {{ s.backend.error }}</p>
      }
      <table class="services">
        <thead
          ><tr
            ><th i18n>Service</th
            ><th i18n="the console's name for the service, the platform's or an adopter manifest's">Named</th
            ><th i18n>State</th><th i18n>Health</th><th i18n>Ports</th></tr
          ></thead
        >
        <tbody>
          @for (svc of services(); track $index) {
            <tr [class.exited]="svc.state === 'exited'">
              <td>{{ svc.service }}</td>
              <td class="named">{{ svc.name ?? '—' }}</td>
              <td>{{ svc.state }}</td>
              <td>{{ svc.health ?? '—' }}</td>
              <td>{{ svc.publishedPorts.length ? svc.publishedPorts.join(', ') : '—' }}</td>
            </tr>
          }
        </tbody>
      </table>
    } @else if (!feed.stack.error()) {
      <p class="loading" i18n>Loading…</p>
    }
  `,
  styleUrl: './stack-widgets.css',
  preserveWhitespaces: true,
})
export class ComposeServicesWidget {
  readonly feed = inject(StackFeed);
  readonly config = input<Record<string, unknown>>({});

  /** The services `config.services` names, or every one when it names none. */
  readonly services = computed(() => {
    const shown = stringList(this.config()['services']);
    return (this.feed.stack.value()?.backend.services ?? []).filter((s) => shows(shown, s.service));
  });

  constructor() {
    this.feed.stack.attach();
  }
}
