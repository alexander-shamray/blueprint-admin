/** How long a stream's lines are collected before they are published: about one frame. */
export const BATCH_MS = 16;

/**
 * A stream's lines, collected for `BATCH_MS` and handed over at once, so a burst costs one copy of a capped buffer and
 * one run of what reads it, not one of each per line. A timer and not an animation frame: a hidden tab gets no frames.
 */
export class LineBatch<T> {
  private held: T[] = [];
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor(
    private readonly cap: number,
    private readonly publish: (batch: readonly T[]) => void,
  ) {}

  add(item: T): void {
    this.held.push(item);
    // A throttled timer must not hold more than the buffer would keep. Trimmed at twice the cap, so rarely.
    if (this.held.length >= 2 * this.cap) this.held = this.held.slice(-this.cap);
    this.timer ??= setTimeout(() => this.flush(), BATCH_MS);
  }

  /** Publishes what is held, now: before anything that says the stream is over. */
  flush(): void {
    const batch = this.held;
    this.discard();
    if (batch.length > 0) this.publish(batch);
  }

  /** Drops what is held: the buffer it was for is being emptied. */
  discard(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    this.held = [];
  }
}

/** `all` with `batch` after it, the oldest dropped past `cap`. */
export function appendCapped<T>(all: readonly T[], batch: readonly T[], cap: number): T[] {
  const over = Math.max(0, all.length + batch.length - cap);
  return over >= all.length ? batch.slice(over - all.length) : all.slice(over).concat(batch);
}
