import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Observable, of } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { ErasureRequestView, HoldersView, ProxyResult } from '../../core/host/host-types';
import { ErasureWidget } from './widgets/erasure-widget';

// What the Erasure widget's spec and the run's share: one request, its holders and the widget over a stub host.

export const holders: HoldersView = {
  reachable: true,
  error: null,
  holders: [
    { name: 'ordering', queue: 'ordering-privacy', pending: 0 },
    { name: 'payments', queue: 'payments-privacy', pending: 2 },
  ],
  completionsPending: 1,
  runbookUrl: 'https://example.test/runbooks/erasure-overdue.md',
};

export const REQUEST_ID = '0199a1b2-0000-7000-8000-000000000300';
export const SUBJECT = '11111111-2222-4333-8444-555555555555';

export function view(over: Partial<ErasureRequestView>): ErasureRequestView {
  return {
    requestId: REQUEST_ID,
    status: 'Open',
    raisedAt: '2026-10-15T12:00:00Z',
    dueAt: '2026-11-14T12:00:00Z',
    closedAt: null,
    reissues: 0,
    responders: ['ordering', 'payments'],
    missing: ['payments'],
    answers: [{ responder: 'ordering', count: 1, counted: true, receivedAt: '2026-10-15T12:00:01Z' }],
    ...over,
  };
}

export function responded(status: number, body: string): ProxyResult {
  return {
    outcome: 'responded',
    status,
    headers: {},
    body,
    bodyTruncated: false,
    bodyError: null,
    elapsedMs: 3,
    correlationId: 'corr-1',
  };
}

/** The Erasure widget over a host whose `proxy`, a mock of the caller's, gives `answers` in turn. */
export function renderErasure(
  proxy: { mockReturnValueOnce(answer: Observable<ProxyResult>): unknown },
  answers: ProxyResult[],
) {
  for (const a of answers) proxy.mockReturnValueOnce(of(a));
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: HostClient,
        useValue: {
          config: () => of({ urls: { gateway: 'http://gw.test/' } }),
          erasureHolders: () => of(holders),
          proxy,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(ErasureWidget);
  fixture.detectChanges();
  return fixture;
}

/** The text of each element `selector` finds, its white space collapsed. */
export function text(fixture: { nativeElement: HTMLElement }, selector: string): string[] {
  return (Array.from(fixture.nativeElement.querySelectorAll(selector)) as HTMLElement[]).map(
    (e) => e.textContent?.replace(/\s+/g, ' ').trim() ?? '',
  );
}
