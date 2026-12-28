import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Subject, map, takeUntil, tap, timeout } from 'rxjs';

/**
 * How long the jobs read, which the phone's page polls, may go unanswered. The host answers it from memory, so silence
 * is the connection's: a workstation asleep refuses nothing, and the browser alone would wait for minutes.
 */
export const JOBS_ANSWER_MS = 8000;

/** What `tailscale serve` answers for a host that is stopped; no read the phone is admitted to answers one itself. */
const FROM_THE_PROXY = [502, 503, 504];

/** Whether the host answers the phone, read off every call the page makes (spec §8). */
@Injectable({ providedIn: 'root' })
export class PhoneConnection {
  private lastAnswer: number | null = null;
  private readonly lost = signal<{ since: number | null } | null>(null);

  /** Set while there is no connection. `since` is the last answer's time, null when there was none. */
  readonly down = this.lost.asReadonly();
  /** Emits when the connection is found lost, to end the reads that wait on it and would hold their polls. */
  readonly dropped = new Subject<void>();

  answered(): void {
    this.lastAnswer = Date.now();
    this.lost.set(null);
  }

  /** A read sent at `sentAt` met no host. An answer that came after it was sent is newer news, so it stands. */
  unanswered(sentAt: number): void {
    if (this.lastAnswer !== null && this.lastAnswer > sentAt) return;
    this.lost.set({ since: this.lastAnswer });
    this.dropped.next();
  }
}

export const watchConnection: HttpInterceptorFn = (request, next) => {
  const connection = inject(PhoneConnection);
  const sentAt = Date.now();
  const noConnection = (): HttpErrorResponse =>
    new HttpErrorResponse({ url: request.url, error: { title: $localize`There is no connection to the console.` } });
  const answer = next(request);
  return (request.url === '/api/jobs' ? answer.pipe(timeout(JOBS_ANSWER_MS)) : answer).pipe(
    tap({
      next: (event) => {
        if (event instanceof HttpResponse) connection.answered();
      },
      error: (e: unknown) => {
        if (e instanceof HttpErrorResponse && e.status !== 0 && !FROM_THE_PROXY.includes(e.status)) {
          connection.answered();
        } else {
          connection.unanswered(sentAt);
        }
      },
    }),
    takeUntil(
      connection.dropped.pipe(
        map(() => {
          throw noConnection();
        }),
      ),
    ),
  );
};
