import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { NEVER, Subject, of } from 'rxjs';
import { HostClient } from '../core/host/host-client';
import { JobEvent, SseClient } from '../core/host/sse-client';
import { ComposeRun, StackFeed } from '../features/stack/stack-feed';
import { OutputPane } from '../shared/output-pane/output-pane';
import { firstRender } from '../first-render-testing';
import { JobOutputWidget } from './job-output-widget';
import { PageJobs } from './page-jobs';
import { WIDGET_CONTEXT } from './widget-context';

describe('JobOutputWidget', async () => {
  let follow: ReturnType<typeof vi.fn>;

  function configure(): void {
    follow = vi.fn(() => NEVER);
    TestBed.configureTestingModule({
      providers: [
        { provide: SseClient, useValue: { follow } },
        { provide: WIDGET_CONTEXT, useValue: { instanceId: 'out', pageId: 'p' } },
      ],
    });
  }

  beforeEach(configure);

  function render(config: Record<string, unknown>) {
    const fixture = TestBed.createComponent(JobOutputWidget);
    fixture.componentRef.setInput('config', config);
    fixture.detectChanges();
    const pane = () =>
      fixture.debugElement.query(By.directive(OutputPane))?.componentInstance as OutputPane | undefined;
    return { fixture, pane };
  }

  await firstRender(() => {
    configure();
    render({ jobId: 'job-1' });
  });

  it('says no job has started yet, then follows the job its page starts or opens', () => {
    const { fixture, pane } = render({ jobId: null });
    expect(fixture.nativeElement.textContent).toContain('No job yet');

    TestBed.inject(PageJobs).show('another-page', 'job-0');
    fixture.detectChanges();
    expect(pane()).toBeUndefined();

    TestBed.inject(PageJobs).show('p', 'job-1');
    fixture.detectChanges();
    expect(pane()?.jobId()).toBe('job-1');
    expect(follow).toHaveBeenCalledWith('job-1');
  });

  it('shows the job its config names, whatever the page starts', () => {
    const { fixture, pane } = render({ jobId: 'job-7' });

    TestBed.inject(PageJobs).show('p', 'job-1');
    fixture.detectChanges();

    expect(pane()?.jobId()).toBe('job-7');
  });

  it('reads a Compose job’s stderr as progress', () => {
    const { fixture, pane } = render({ jobId: 'up-1' });
    expect(pane()?.composeStderr()).toBe(false);

    TestBed.inject(ComposeRun).started('up-1', 'Up');
    fixture.detectChanges();

    expect(pane()?.composeStderr()).toBe(true);
  });

  describe('a stress run’s staircase', () => {
    const progress = { users: 50, maxUsers: 400, elapsed: '1m10.0s', step: 1, holding: true };
    let stack: ReturnType<typeof vi.fn>;
    let events: Subject<JobEvent>;

    beforeEach(() => {
      stack = vi.fn(() => of({ stressRun: { job: { id: 'stress-1' }, progress, knee: null } }));
      events = new Subject<JobEvent>();
      follow.mockImplementation(() => events.asObservable());
      TestBed.overrideProvider(HostClient, { useValue: { stack } });
    });

    /** The feed's first read is a timer tick, a macrotask after the effect that attaches it. */
    const settle = () => new Promise((resolve) => setTimeout(resolve, 20));
    const k6Line = () =>
      events.next({
        kind: 'line',
        line: {
          sequence: 0,
          at: '',
          stream: 'Stdout',
          text: 'running (1m10.0s), 050/400 VUs, 9 complete and 0 interrupted iterations',
        },
      });

    it('reads the stack only once the job has printed a k6 line, and hands the pane the progress of its own job', async () => {
      const { fixture, pane } = render({ jobId: 'stress-1' });
      await settle();
      expect(stack).not.toHaveBeenCalled();

      k6Line();
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();

      expect(stack).toHaveBeenCalled();
      expect(pane()?.staircase()).toEqual(progress);
    });

    it('stops reading the stack once the page’s job changes to one that printed no k6 line', async () => {
      const { fixture } = render({ jobId: 'stress-1' });
      const release = vi.fn();
      const attach = vi.spyOn(TestBed.inject(StackFeed).stack, 'attach').mockReturnValue(release);

      k6Line();
      fixture.detectChanges();
      await settle();
      expect(attach).toHaveBeenCalledTimes(1);
      expect(release).not.toHaveBeenCalled();

      fixture.componentRef.setInput('config', { jobId: 'plain-1' });
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();

      expect(release).toHaveBeenCalledTimes(1);
      expect(attach).toHaveBeenCalledTimes(1);
    });

    it('hands a job that is not the stress run’s nothing', async () => {
      const { fixture, pane } = render({ jobId: 'load-1' });

      k6Line();
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();

      expect(stack).toHaveBeenCalled();
      expect(pane()?.staircase()).toBeNull();
    });
  });
});
