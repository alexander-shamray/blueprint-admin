import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Subject, of } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { HoldersView, ProxyResult } from '../../core/host/host-types';
import { firstRender } from '../../first-render-testing';
import { ErasureRun } from './erasure-run';
import { REQUEST_ID, SUBJECT, holders, renderErasure, responded, text, view } from './erasure-testing';
import { ErasureWidget } from './widgets/erasure-widget';

// Which request the run shows, reads and links to, as the Erasure widget shows it.
describe('ErasureRun', async () => {
  let proxy: ReturnType<typeof vi.fn>;

  function render(answers: ProxyResult[]) {
    proxy = vi.fn();
    return renderErasure(proxy, answers);
  }

  await firstRender(() => render([]));

  it('reads the holders again on opening when the broker had not answered the first read', () => {
    const unreachable: HoldersView = { ...holders, reachable: false, error: 'connection refused' };
    const erasureHolders = vi.fn().mockReturnValueOnce(of(unreachable)).mockReturnValue(of(holders));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: HostClient,
          useValue: { config: () => of({ urls: { gateway: '' } }), erasureHolders, proxy: vi.fn() },
        },
      ],
    });
    TestBed.inject(ErasureRun);

    const fixture = TestBed.createComponent(ErasureWidget);
    fixture.detectChanges();

    expect(erasureHolders).toHaveBeenCalledTimes(2);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).toBeNull();

    TestBed.createComponent(ErasureWidget).detectChanges();
    expect(erasureHolders).toHaveBeenCalledTimes(2);
  });

  it('links the raise from the request it raised, and from no other request read after it', () => {
    const other = '0199a1b2-0000-7000-8000-000000000301';
    const fixture = render([
      responded(200, JSON.stringify(REQUEST_ID)),
      responded(200, JSON.stringify(view({}))),
      responded(200, JSON.stringify(view({ requestId: other }))),
      responded(200, JSON.stringify(view({}))),
    ]);
    const run = fixture.componentInstance.run;
    fixture.componentInstance.subject.set(SUBJECT);
    fixture.componentInstance.raise();
    fixture.detectChanges();
    expect(text(fixture, '.facts a')).toEqual(['trace the raise']);

    run.requestId.set(other);
    run.read();
    fixture.detectChanges();
    expect(text(fixture, '.request code')).toEqual([other]);
    expect(text(fixture, '.facts a')).toEqual([]);

    run.requestId.set(REQUEST_ID);
    run.read();
    fixture.detectChanges();
    expect(text(fixture, '.facts a')).toEqual(['trace the raise']);
  });

  it('reads the request it reissued, though the input was edited since', () => {
    const fixture = render([
      responded(200, JSON.stringify(view({ status: 'Overdue' }))),
      responded(204, ''),
      responded(200, JSON.stringify(view({ reissues: 1 }))),
    ]);
    const run = fixture.componentInstance.run;
    run.requestId.set(REQUEST_ID);
    run.read();
    run.requestId.set('0199a1b2-0000-7000-8000-000000000301');
    run.reissue();

    expect(proxy.mock.calls[2][0]).toMatchObject({
      method: 'GET',
      url: `http://gw.test/api/v1/privacy/erasure-requests/${REQUEST_ID}`,
    });
    expect(run.request()?.reissues).toBe(1);
  });

  it('leaves the request on screen alone when another was read while the reissue was out', () => {
    const other = '0199a1b2-0000-7000-8000-000000000301';
    const reissue = new Subject<ProxyResult>();
    const fixture = render([responded(200, JSON.stringify(view({ status: 'Overdue' })))]);
    const run = fixture.componentInstance.run;
    run.requestId.set(REQUEST_ID);
    run.read();
    proxy
      .mockReturnValueOnce(reissue)
      .mockReturnValueOnce(of(responded(200, JSON.stringify(view({ requestId: other })))));
    run.reissue();
    run.requestId.set(other);
    run.read();
    reissue.next(responded(204, ''));
    reissue.complete();

    expect(proxy).toHaveBeenCalledTimes(3);
    expect(run.request()?.requestId).toBe(other);
  });
});
