import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { JobEvent, SseClient } from '../../core/host/sse-client';
import { firstRender } from '../../first-render-testing';
import { MAX_ENTRIES, OutputPane } from './output-pane';
import { BATCH_MS } from '../line-batch';

await firstRender(() => {
  vi.useFakeTimers();
  const events = new Subject<JobEvent>();
  const sse = { follow: () => events.asObservable() };
  TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
  const fixture = TestBed.createComponent(OutputPane);
  fixture.componentRef.setInput('jobId', 'j1');
  fixture.detectChanges();
  events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stderr', text: 'one' } });
  events.next({ kind: 'exited', exitCode: 3 });
  vi.advanceTimersByTime(BATCH_MS);
  fixture.detectChanges();
});

describe('OutputPane', () => {
  // A stream's lines are published a batch at a time (LineBatch), so a test moves the clock before it reads them.
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('renders lines as they arrive and the exit code at the end', async () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();

    events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'one' } });
    events.next({ kind: 'line', line: { sequence: 1, at: '', stream: 'Stderr', text: 'two' } });
    events.next({ kind: 'exited', exitCode: 3 });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    const pre = fixture.nativeElement.querySelector('pre') as HTMLElement;
    expect(sse.follow).toHaveBeenCalledWith('j1');
    expect(pre.textContent).toContain('one');
    expect(pre.querySelector('.stderr')?.textContent?.trim()).toBe('[stderr] two');
    expect(pre.textContent).not.toContain('[stderr] one');
    expect(fixture.nativeElement.textContent).toContain('exited 3');
  });

  it('keeps the newest lines only, so a long job holds a bounded log', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();

    for (let i = 0; i < MAX_ENTRIES + 3; i++) {
      events.next({ kind: 'line', line: { sequence: i, at: '', stream: 'Stdout', text: `line ${i}` } });
    }

    vi.advanceTimersByTime(BATCH_MS);
    const entries = fixture.componentInstance.entries();
    expect(entries.length).toBe(MAX_ENTRIES);
    expect(entries[0].text).toBe('line 3');
    expect(entries[entries.length - 1].text).toBe(`line ${MAX_ENTRIES + 2}`);
  });

  it('drops the lines still held when it follows another job, and has them all by the time it reports the exit', () => {
    const first = new Subject<JobEvent>();
    const second = new Subject<JobEvent>();
    const sse = { follow: vi.fn((id: string) => (id === 'j1' ? first : second).asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    const pane = fixture.componentInstance;
    let atExit: string[] = [];
    pane.exited.subscribe(() => (atExit = pane.entries().map((e) => e.text)));
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();
    first.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'of the first job' } });

    fixture.componentRef.setInput('jobId', 'j2');
    fixture.detectChanges();
    vi.advanceTimersByTime(BATCH_MS);
    expect(pane.entries()).toEqual([]);

    second.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'of the second' } });
    second.next({ kind: 'exited', exitCode: 0 });
    expect(atExit).toEqual(['of the second']);
  });

  it('scrolls to the newest line once the batch holding it is on the page', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();
    const pre = fixture.nativeElement.querySelector('pre') as HTMLElement;
    // jsdom lays nothing out: the height is the text's own length, and the scroll position a plain field.
    let top = 0;
    Object.defineProperty(pre, 'scrollHeight', { get: () => pre.textContent?.length ?? 0 });
    Object.defineProperty(pre, 'scrollTop', { get: () => top, set: (v: number) => (top = v) });

    events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'one' } });
    events.next({ kind: 'line', line: { sequence: 1, at: '', stream: 'Stdout', text: 'two' } });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    expect(pre.textContent).toContain('two');
    expect(top).toBe(pre.textContent?.length);
  });

  it('is a log that is read on demand and never announced line by line, with a status that says only start and end', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();

    const pre = fixture.nativeElement.querySelector('pre') as HTMLElement;
    const status = fixture.nativeElement.querySelector('[role="status"]') as HTMLElement;
    expect(pre.getAttribute('role')).toBe('log');
    expect(pre.getAttribute('aria-live')).toBe('off');
    expect(pre.getAttribute('tabindex')).toBe('0');
    expect(status.textContent).toContain('A job is running');

    events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'Container sql Started' } });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();
    expect(status.textContent).not.toContain('Container sql');

    events.next({ kind: 'exited', exitCode: 0 });
    fixture.detectChanges();
    expect(status.textContent?.trim()).toBe('The job exited 0.');
  });

  it('marks every stderr line by default, and for a Compose job only the lines that say something failed', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();
    events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stderr', text: 'Pulling the layers' } });
    events.next({ kind: 'line', line: { sequence: 1, at: '', stream: 'Stderr', text: 'Error response from daemon' } });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();
    const marked = () => Array.from(fixture.nativeElement.querySelectorAll('pre .stderr')).length;
    expect(marked()).toBe(2);

    fixture.componentRef.setInput('composeStderr', true);
    fixture.detectChanges();

    expect(marked()).toBe(1);
    expect(fixture.nativeElement.querySelector('pre .stderr')?.textContent).toContain('Error response');
  });

  it('reads a job that writes Compose progress as Compose though nobody said so', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'recreate');
    fixture.detectChanges();
    const send = (sequence: number, text: string) =>
      events.next({ kind: 'line', line: { sequence, at: '', stream: 'Stderr', text } });

    send(0, ' Container commerce-ordering-1  Recreate');
    send(1, ' Network commerce_default  Creating');
    send(2, 'Error response from daemon');
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    const marked = Array.from(fixture.nativeElement.querySelectorAll('pre .stderr')).map((e) =>
      (e as HTMLElement).textContent?.trim(),
    );
    expect(marked).toEqual(['[stderr] Error response from daemon']);
  });

  it("keeps the mark on a job's own stderr lines after it wrote Compose progress, nobody having said Compose", () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'stress');
    fixture.detectChanges();
    const send = (sequence: number, text: string) =>
      events.next({ kind: 'line', line: { sequence, at: '', stream: 'Stderr', text } });

    send(0, 'k6 could not start');
    send(1, ' Container commerce-ordering-1  Started');
    send(2, 'The stack stopped before the run; the stress run stops here.');
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    const marked = Array.from(fixture.nativeElement.querySelectorAll('pre .stderr')).map((e) =>
      (e as HTMLElement).textContent?.trim(),
    );
    expect(marked).toEqual([
      '[stderr] k6 could not start',
      '[stderr] The stack stopped before the run; the stress run stops here.',
    ]);
  });

  it('marks the verdicts a Reset writes on stderr when it stops, in a Compose pane', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'reset');
    fixture.componentRef.setInput('composeStderr', true);
    fixture.detectChanges();
    const send = (sequence: number, text: string) =>
      events.next({ kind: 'line', line: { sequence, at: '', stream: 'Stderr', text } });

    send(0, 'Pulling the layers');
    send(1, 'not ready after 120 s: ordering, payments');
    send(2, 'docker compose up -d --wait exited with 1; the reset stops here.');
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    const marked = Array.from(fixture.nativeElement.querySelectorAll('pre .stderr')).map((e) =>
      (e as HTMLElement).textContent?.trim(),
    );
    expect(marked).toEqual([
      '[stderr] not ready after 120 s: ordering, payments',
      '[stderr] docker compose up -d --wait exited with 1; the reset stops here.',
    ]);
  });

  it('shows the stream error and keeps the lines already received', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();

    events.next({ kind: 'line', line: { sequence: 0, at: '', stream: 'Stdout', text: 'one' } });
    events.error(new Error('The host closed the job stream.'));
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.error')?.textContent).toContain('The host closed the job stream.');
    expect(fixture.nativeElement.querySelector('pre')?.textContent).toContain('one');
  });

  it('tabulates the images a Compose job pulls, and leaves their lines out of the log until asked', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'up');
    fixture.componentRef.setInput('composeStderr', true);
    fixture.detectChanges();
    const send = (sequence: number, event: object) =>
      events.next({ kind: 'line', line: { sequence, at: '', stream: 'Stderr', text: JSON.stringify(event) } });

    send(0, { id: 'Image grafana/otel-lgtm:0.37.0', status: 'Working', text: 'Pulling' });
    send(1, {
      id: '3c5e70de2899',
      parent_id: 'Image grafana/otel-lgtm:0.37.0',
      status: 'Working',
      text: 'Downloading',
      details: '241.2MB',
      current: 241_200_000,
      total: 900_400_000,
    });
    send(2, { id: 'Image redis:7.4.11-alpine', status: 'Working', text: 'Pulling' });
    send(3, { id: 'Container commerce-sql-1', status: 'Done', text: 'Healthy' });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    const pull = fixture.nativeElement.querySelector('section.pull') as HTMLElement;
    const rows = Array.from(pull.querySelectorAll('tbody tr')) as HTMLElement[];
    expect(pull.querySelector('.pull-summary')?.textContent).toContain('Images left to pull: 2 of 2');
    expect(rows.map((r) => r.querySelector('th')?.textContent)).toEqual([
      'grafana/otel-lgtm:0.37.0',
      'redis:7.4.11-alpine',
    ]);
    expect(rows[0].querySelector('.size')?.textContent).toBe('241 MB / 900 MB');
    expect(rows[0].querySelector('.state')?.textContent).toBe('downloading');
    expect(rows[1].querySelector('.state')?.textContent).toBe('waiting');

    const pre = fixture.nativeElement.querySelector('pre') as HTMLElement;
    expect(pre.textContent).not.toContain('3c5e70de2899');
    expect(pre.textContent).not.toContain('Container commerce-sql-1');
    expect(pre.querySelector('.stderr')).toBeNull();

    (fixture.nativeElement.querySelector('button.pull-lines') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(pre.textContent).toContain(' 3c5e70de2899  Downloading 241.2MB');
    expect(pre.textContent).toContain(' Container commerce-sql-1  Healthy');
  });

  it('marks a line Compose reports as an error, though it is JSON', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'up');
    fixture.componentRef.setInput('composeStderr', true);
    fixture.detectChanges();

    events.next({
      kind: 'line',
      line: { sequence: 0, at: '', stream: 'Stderr', text: '{"id":"Container sql-1","status":"Error","text":"Error"}' },
    });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('pre .stderr')?.textContent).toContain('Container sql-1');
  });

  it('turns an image’s row failed on the failure line, though that line stays in the log', () => {
    const events = new Subject<JobEvent>();
    const sse = { follow: vi.fn(() => events.asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'up');
    fixture.componentRef.setInput('composeStderr', true);
    fixture.detectChanges();

    const image = 'Image grafana/otel-lgtm:0.37.0';
    events.next({
      kind: 'line',
      line: { sequence: 0, at: '', stream: 'Stderr', text: JSON.stringify({ id: image, text: 'Pulling' }) },
    });
    events.next({
      kind: 'line',
      line: {
        sequence: 1,
        at: '',
        stream: 'Stderr',
        text: JSON.stringify({ id: image, status: 'Error', text: 'Error' }),
      },
    });
    vi.advanceTimersByTime(BATCH_MS);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('section.pull tbody tr .state')?.textContent).toBe('failed');
    expect(fixture.nativeElement.querySelector('pre .stderr')?.textContent).toContain('grafana/otel-lgtm:0.37.0');
  });

  it('fills its parent only when asked, so a tile scrolls its log rather than itself', () => {
    TestBed.configureTestingModule({
      imports: [OutputPane],
      providers: [{ provide: SseClient, useValue: { follow: vi.fn() } }],
    });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.detectChanges();
    expect(fixture.nativeElement.classList).not.toContain('fill');

    fixture.componentRef.setInput('fill', true);
    fixture.detectChanges();
    expect(fixture.nativeElement.classList).toContain('fill');
  });

  it('clears a previous stream error when it follows another job', () => {
    const first = new Subject<JobEvent>();
    const second = new Subject<JobEvent>();
    const sse = { follow: vi.fn((id: string) => (id === 'j1' ? first : second).asObservable()) };
    TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
    const fixture = TestBed.createComponent(OutputPane);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.detectChanges();
    first.error(new Error('The host closed the job stream.'));
    fixture.detectChanges();

    fixture.componentRef.setInput('jobId', 'j2');
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.error')).toBeNull();
  });

  describe('a Compose job’s containers and a multi-step job’s steps', () => {
    const open = (events: Subject<JobEvent>) => {
      const sse = { follow: vi.fn(() => events.asObservable()) };
      TestBed.configureTestingModule({ imports: [OutputPane], providers: [{ provide: SseClient, useValue: sse }] });
      const fixture = TestBed.createComponent(OutputPane);
      fixture.componentRef.setInput('jobId', 'j1');
      fixture.componentRef.setInput('composeStderr', true);
      fixture.detectChanges();
      return fixture;
    };
    const send = (events: Subject<JobEvent>, sequence: number, text: string, stream: 'Stdout' | 'Stderr' = 'Stderr') =>
      events.next({
        kind: 'line',
        line: { sequence, at: new Date(Date.UTC(2026, 9, 28, 10, 0, sequence)).toISOString(), stream, text },
      });

    it('tabulates the containers, settled ones counted, and leaves their lines in the log behind the toggle', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, '{"id":"Container commerce-sql-1","status":"Working","text":"Waiting"}');
      send(events, 1, '{"id":"Container commerce-gateway-1","status":"Working","text":"Waiting"}');
      send(events, 4, '{"id":"Container commerce-sql-1","status":"Done","text":"Healthy"}');
      send(events, 5, '{"id":"Network commerce_default","status":"Done","text":"Created"}');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      const section = fixture.nativeElement.querySelector('section.containers') as HTMLElement;
      expect(section.querySelector('.pull-summary')?.textContent).toBe('Containers settled: 1 of 2');
      const rows = Array.from(section.querySelectorAll('tbody tr')) as HTMLElement[];
      expect(rows.map((r) => [r.className, ...Array.from(r.children, (c) => c.textContent?.trim())])).toEqual([
        ['settled', 'commerce-sql-1', 'healthy', '4s'],
        ['working', 'commerce-gateway-1', 'waiting', ''],
      ]);

      const pre = fixture.nativeElement.querySelector('pre') as HTMLElement;
      expect(pre.textContent).toContain(' Network commerce_default  Created');
      expect(pre.textContent).not.toContain('Container commerce-sql-1');

      (fixture.nativeElement.querySelector('button.pull-lines') as HTMLButtonElement).click();
      fixture.detectChanges();
      expect(pre.textContent).toContain(' Container commerce-sql-1  Healthy');
    });

    it('turns a container whose line says Error to failed and keeps that line in the log', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, '{"id":"Container commerce-sql-1","status":"Error","text":"Error"}');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      expect(fixture.nativeElement.querySelector('.container-table tbody tr')?.className).toBe('failed');
      expect(fixture.nativeElement.querySelector('pre')?.textContent).toContain('Container commerce-sql-1  Error');
    });

    it('turns a container to failed when its last line is a plain-text Error, and marks that line in the log', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, ' Container ordering-api-1  Recreate');
      send(events, 1, ' Container ordering-api-1  Starting');
      send(events, 2, ' Container ordering-api-1  Error');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      const section = fixture.nativeElement.querySelector('section.containers') as HTMLElement;
      expect(section.querySelector('tbody tr')?.className).toBe('failed');
      expect(section.querySelector('.pull-summary')?.textContent).toBe('Containers settled: 1 of 1');
      const marked = Array.from(
        fixture.nativeElement.querySelectorAll('pre .stderr'),
        (e) => (e as HTMLElement).textContent,
      );
      expect(marked).toEqual([expect.stringContaining('Container ordering-api-1  Error')]);
      // PROBLEM alone would mark the line, so the entry's own flag is what shows the tracker's verdict reached it.
      expect(fixture.componentInstance.entries().at(-1)?.failed).toBe(true);
    });

    it('keeps the steps it has read when a reconnect names them again', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      events.next({ kind: 'steps', steps: ['k6', 'run'] });
      send(events, 0, '== k6 (job j-1)', 'Stdout');
      events.next({ kind: 'steps', steps: ['k6', 'run'] });
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      expect(fixture.nativeElement.querySelector('.steps li')?.className).toBe('running');
    });

    it('shows no tables for a job that names no container and pulls no image', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, 'plain output', 'Stdout');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      expect(fixture.nativeElement.querySelector('.tables')).toBeNull();
      expect(fixture.nativeElement.querySelector('.steps')).toBeNull();
    });

    it('strips the steps the host names, moves them on at their markers and ends the running one with the job', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);
      const strip = () =>
        Array.from(fixture.nativeElement.querySelectorAll('.steps li'), (li) =>
          Array.from((li as HTMLElement).children, (c) => c.textContent?.trim()).join(' '),
        );

      events.next({ kind: 'steps', steps: ['down -v', 'up -d --wait', 'readiness'] });
      fixture.detectChanges();
      expect(strip()).toEqual(['down -v pending', 'up -d --wait pending', 'readiness pending']);

      send(events, 0, '$ docker compose down -v', 'Stdout');
      send(events, 3, '$ docker compose --progress json up -d --wait', 'Stdout');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();
      expect(strip()).toEqual(['down -v done 3s', 'up -d --wait running', 'readiness pending']);

      send(events, 9, 'docker compose up exited with 1; the reset stops here.');
      events.next({ kind: 'exited', exitCode: 1 });
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();
      expect(strip()).toEqual([
        'down -v done 3s',
        'up -d --wait failed 6s docker compose up exited with 1; the reset stops here.',
        'readiness not run',
      ]);
      expect(fixture.nativeElement.querySelector('pre')?.textContent).toContain('$ docker compose down -v');
    });

    it('draws a k6 run as its latest progress line and keeps the lines behind the toggle', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, 'running (0m42.0s), 05/10 VUs, 812 complete and 0 interrupted iterations', 'Stdout');
      send(events, 1, 'query     [   1% ] 00/10 VUs  0m00.9s/3m0s  1.00 iters/s', 'Stdout');
      send(events, 4, 'command • [   0% ] waiting    09.1s', 'Stdout');
      send(events, 2, 'running (0m43.0s), 06/10 VUs, 830 complete and 1 interrupted iterations', 'Stdout');
      send(events, 3, 'k6 exit: 0', 'Stdout');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      const el = fixture.nativeElement as HTMLElement;
      expect(el.querySelector('.k6 .pull-summary')?.textContent).toBe(
        'k6 · 0:43 · 6 of 10 users · 830 iterations complete, 1 interrupted',
      );
      const bar = el.querySelector('.k6 progress') as HTMLProgressElement;
      expect([bar.value, bar.max]).toEqual([6, 10]);
      expect(el.querySelectorAll('.k6 progress')).toHaveLength(1);
      expect(el.querySelector('pre')?.textContent).toBe('k6 exit: 0\n');

      (el.querySelector('.pull-lines') as HTMLButtonElement).click();
      fixture.detectChanges();
      expect(el.querySelector('pre')?.textContent).toContain('running (0m42.0s)');
    });

    it('draws the length of a one-scenario run and the staircase the host counted, the segment k6 is in marked', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);
      fixture.componentRef.setInput('staircase', {
        users: 50,
        maxUsers: 400,
        elapsed: '1m10.0s',
        step: 2,
        holding: true,
      });

      send(events, 0, 'running (1m10.0s), 050/400 VUs, 9 complete and 0 interrupted iterations', 'Stdout');
      send(events, 1, 'journey   [  10% ] 050/400 VUs  1m10.0s/17m30s', 'Stdout');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      const el = fixture.nativeElement as HTMLElement;
      expect(el.querySelector('.k6 .pull-summary')?.textContent).toContain('1:10 of 17:30');
      const bars = Array.from(el.querySelectorAll<HTMLProgressElement>('.k6 progress'), (p) => [p.value, p.max]);
      expect(bars).toEqual([
        [50, 400],
        [70, 1050],
      ]);
      expect(
        Array.from(el.querySelectorAll('.staircase li'), (li) => `${li.className} ${li.textContent?.trim()}`),
      ).toEqual(['done Ramp 1', 'done Hold 1', 'done Ramp 2', 'current Hold 2']);
      expect(el.querySelector('.staircase [aria-current="step"]')?.textContent?.trim()).toBe('Hold 2');
    });

    it('draws a staircase only for a run that has printed a progress line, and ends it when k6 has stopped', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);
      fixture.componentRef.setInput('staircase', {
        users: 0,
        maxUsers: 400,
        elapsed: '17m30s',
        step: 1,
        holding: false,
      });
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.staircase')).toBeNull();

      send(events, 0, 'running (17m31.0s), 000/400 VUs, 900 complete and 194 interrupted iterations', 'Stdout');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      expect(
        Array.from(fixture.nativeElement.querySelectorAll('.staircase li'), (li) => (li as HTMLElement).className),
      ).toEqual(['done', 'done']);
    });

    it('lists the surfaces of Reset’s readiness wait, ticks them as the polls drop them, and counts down to the host’s cap', () => {
      // The clock is the test's, so the time left is one exact figure, and moves only when the test moves it.
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-10-20T10:00:00Z'));
      try {
        const events = new Subject<JobEvent>();
        const fixture = open(events);
        const sendNow = (sequence: number, text: string) =>
          events.next({ kind: 'line', line: { sequence, at: new Date().toISOString(), stream: 'Stdout', text } });
        const list = () =>
          Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.surfaces li'), (li) =>
            li.textContent?.replace(/\s+/g, ' ').trim(),
          );
        const summary = () => fixture.nativeElement.querySelector('.readiness .pull-summary')?.textContent;

        sendNow(0, '== readiness: up to 120 s');
        sendNow(1, 'waiting for: gateway, ordering');
        sendNow(2, 'waiting for: ordering');
        vi.advanceTimersByTime(BATCH_MS);
        fixture.detectChanges();

        expect(list()).toEqual(['gateway answers', 'ordering waiting']);
        expect(summary()).toBe('Surfaces answering: 1 of 2 · 2:00 left of 2:00');
        // The polls leave the log; the marker stays in it.
        expect(fixture.nativeElement.querySelector('pre')?.textContent).toBe('== readiness: up to 120 s\n');

        // Only the once-a-second tick moves the countdown: nothing else here redraws it. One second shows any slower
        // tick; thirty more show it keeps going.
        vi.advanceTimersByTime(1_000);
        fixture.detectChanges();
        expect(summary()).toBe('Surfaces answering: 1 of 2 · 1:59 left of 2:00');

        vi.advanceTimersByTime(29_000);
        fixture.detectChanges();
        expect(summary()).toBe('Surfaces answering: 1 of 2 · 1:30 left of 2:00');

        sendNow(3, 'ready: gateway, ordering');
        vi.advanceTimersByTime(BATCH_MS);
        fixture.detectChanges();

        expect(list()).toEqual(['gateway answers', 'ordering answers']);
        expect(summary()).toBe('Ready: 2 of 2 surfaces answer');
        expect(fixture.nativeElement.querySelector('pre')?.textContent).toContain('ready: gateway, ordering');
      } finally {
        vi.useRealTimers();
      }
    });

    it('turns the surfaces the cap named failed', () => {
      const events = new Subject<JobEvent>();
      const fixture = open(events);

      send(events, 0, '== readiness: up to 120 s', 'Stdout');
      send(events, 1, 'waiting for: ordering, bff', 'Stdout');
      send(events, 2, 'not ready after 120 s: ordering', 'Stderr');
      vi.advanceTimersByTime(BATCH_MS);
      fixture.detectChanges();

      const el = fixture.nativeElement as HTMLElement;
      expect(Array.from(el.querySelectorAll('.surfaces li'), (li) => li.className)).toEqual(['failed', 'up']);
      expect(el.querySelector('.readiness .pull-summary')?.textContent).toBe('Not ready: 1 of 2 surfaces answer');
    });
  });
});
