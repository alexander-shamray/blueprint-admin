import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { hostErrorText } from '../core/host/host-error';
import { JOBS_ANSWER_MS, PhoneConnection, watchConnection } from './phone-connection';

const START = Date.UTC(2026, 11, 29, 10, 0, 0);

let connection: PhoneConnection;
let backend: HttpTestingController;
let failures: string[];

/** Sends a read as a feed does, and keeps what its failure would say on the page. */
function send(url: string): TestRequest {
  TestBed.inject(HttpClient)
    .get(url)
    .subscribe({ error: (e: unknown) => failures.push(hostErrorText(e)) });
  return backend.expectOne(url);
}

describe('PhoneConnection', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(START);
    failures = [];
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([watchConnection])), provideHttpClientTesting()],
    });
    connection = TestBed.inject(PhoneConnection);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => vi.useRealTimers());

  it('is down since the last answer once a read meets no host, and up again at the next answer', () => {
    send('/api/stack').flush({});
    vi.advanceTimersByTime(3000);
    send('/api/stack').error(new ProgressEvent('error'));

    expect(connection.down()).toEqual({ since: START });
    expect(failures).toEqual(['There is no connection to the console.']);

    send('/api/stack').flush({});
    expect(connection.down()).toBeNull();
  });

  it('is down with no time when no answer ever came', () => {
    send('/api/stack').error(new ProgressEvent('error'));

    expect(connection.down()).toEqual({ since: null });
  });

  it.each([502, 503, 504])('takes a %i as the proxy answering for a host that is stopped', (status) => {
    send('/api/stack').flush('', { status, statusText: 'x' });

    expect(connection.down()).toEqual({ since: null });
  });

  it("keeps the host's own refusal as an answer, in the host's words", () => {
    send('/api/stack').flush({ detail: 'Not on the list.' }, { status: 403, statusText: 'Forbidden' });

    expect(connection.down()).toBeNull();
    expect(failures).toEqual(['Not on the list.']);
  });

  it('takes a jobs read that is not answered in time as no connection, and ends the other reads that wait', () => {
    send('/api/jobs').flush([]);
    vi.advanceTimersByTime(1000);
    const stack = send('/api/stack');
    const jobs = send('/api/jobs');

    vi.advanceTimersByTime(JOBS_ANSWER_MS - 1);
    expect(connection.down()).toBeNull();
    vi.advanceTimersByTime(1);

    expect(connection.down()).toEqual({ since: START });
    expect([stack.cancelled, jobs.cancelled]).toEqual([true, true]);
    expect(failures).toEqual(['There is no connection to the console.', 'There is no connection to the console.']);
  });

  it('lets another read take as long as the host needs', () => {
    const stack = send('/api/stack');
    vi.advanceTimersByTime(JOBS_ANSWER_MS * 3);

    expect(stack.cancelled).toBe(false);
    expect(connection.down()).toBeNull();
  });

  it('is not down for a read that failed after a newer answer came', () => {
    const slow = send('/api/stack');
    vi.advanceTimersByTime(1000);
    send('/api/jobs').flush([]);
    slow.error(new ProgressEvent('error'));

    expect(connection.down()).toBeNull();
  });
});
