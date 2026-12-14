import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { HostClient } from '../../../core/host/host-client';
import { OutboxView } from '../../../core/host/host-types';
import { firstRender } from '../../../first-render-testing';
import { OutboxWidget } from './outbox-widget';

const outbox: OutboxView = {
  reachable: true,
  error: null,
  services: [
    {
      service: 'Inventory.Api',
      lanes: [
        { lane: 'Broker', oldestAgeSeconds: 1820, pending: 3, abandoned: 1 },
        { lane: 'Local', oldestAgeSeconds: 0.25, pending: 0, abandoned: 0 },
      ],
      deliveryLagP95Seconds: 0.09,
    },
    {
      service: 'Loyalty.Api',
      lanes: [{ lane: 'Broker', oldestAgeSeconds: 4.2, pending: 1, abandoned: null }],
      deliveryLagP95Seconds: null,
    },
    { service: 'Notifications.Worker', lanes: [], deliveryLagP95Seconds: 7200 },
  ],
};

function text(el: Element | null): string {
  return el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
}

describe('OutboxWidget', async () => {
  let telemetryOutbox: ReturnType<typeof vi.fn>;

  function configure(): void {
    vi.useFakeTimers();
    telemetryOutbox = vi.fn(() => of(outbox));
    TestBed.configureTestingModule({ providers: [{ provide: HostClient, useValue: { telemetryOutbox } }] });
  }

  beforeEach(configure);

  afterEach(() => {
    vi.useRealTimers();
  });

  async function render(config: Record<string, unknown> = { services: [] }) {
    const fixture = TestBed.createComponent(OutboxWidget);
    fixture.componentRef.setInput('config', config);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(1);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    return { fixture, element, rows: () => [...element.querySelectorAll('table.outbox tbody tr')].map(text) };
  }

  await firstRender(() => {
    configure();
    return render();
  });

  it('prints a row per lane, the service and its delivery lag once beside its lanes, and a dash where unknown', async () => {
    const { element, rows } = await render();

    expect([...element.querySelectorAll('table.outbox th')].map(text)).toEqual([
      'Service',
      'Lane',
      'Oldest age',
      'Pending',
      'Abandoned',
      'Delivery lag p95',
    ]);
    expect(rows()).toEqual([
      'Inventory.Api Broker 30 min 3 1 90 ms',
      'Local 250 ms 0 0',
      'Loyalty.Api Broker 4.2 s 1 — —',
      'Notifications.Worker — — — — 2.0 h',
    ]);
    expect([...element.querySelectorAll('td.abandoned')].map(text)).toEqual(['1']);
  });

  it('shows only the services it names, a service the console does not list among them', async () => {
    const { rows } = await render({ services: ['Loyalty.Api'] });

    expect(rows()).toEqual(['Loyalty.Api Broker 4.2 s 1 — —']);
  });

  it('says the outbox is unavailable, with the reason, when the host reports it unreachable', async () => {
    telemetryOutbox.mockReturnValue(of({ reachable: false, error: 'Prometheus answered 502', services: [] }));
    const { element } = await render();

    expect(text(element.querySelector('.outbox'))).toBe('Outbox unavailable: Prometheus answered 502');
  });

  it('says no service records an outbox rather than showing an empty table', async () => {
    telemetryOutbox.mockReturnValue(of({ reachable: true, error: null, services: [] }));
    const { element } = await render();

    expect(text(element.querySelector('.outbox'))).toBe('No service records an outbox yet.');
  });

  it('polls every 15 seconds and recovers after a failed read', async () => {
    telemetryOutbox.mockReturnValueOnce(throwError(() => new Error('network down')));
    const { fixture, element, rows } = await render();

    expect(text(element.querySelector('.outbox'))).toContain('network down');

    await vi.advanceTimersByTimeAsync(15000);
    fixture.detectChanges();

    expect(telemetryOutbox).toHaveBeenCalledTimes(2);
    expect(rows()).toHaveLength(4);
  });
});
