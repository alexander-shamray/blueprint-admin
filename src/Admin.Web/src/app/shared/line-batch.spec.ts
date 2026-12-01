import { BATCH_MS, LineBatch, appendCapped } from './line-batch';

describe('LineBatch', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function batching(cap = 100) {
    const published: number[][] = [];
    return { published, batch: new LineBatch<number>(cap, (b) => published.push([...b])) };
  }

  it('publishes a burst once, after the wait, and starts a new batch for what comes later', () => {
    const { published, batch } = batching();
    batch.add(1);
    batch.add(2);
    expect(published).toEqual([]);

    vi.advanceTimersByTime(BATCH_MS);
    batch.add(3);
    vi.advanceTimersByTime(BATCH_MS);

    expect(published).toEqual([[1, 2], [3]]);
  });

  it('flushes at once, leaving no timer to publish again, and publishes nothing when empty', () => {
    const { published, batch } = batching();
    batch.add(1);

    batch.flush();
    batch.flush();
    vi.advanceTimersByTime(BATCH_MS);

    expect(published).toEqual([[1]]);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('discards what is held', () => {
    const { published, batch } = batching();
    batch.add(1);

    batch.discard();
    vi.advanceTimersByTime(BATCH_MS);

    expect(published).toEqual([]);
  });

  it('holds under twice the cap however long the timer is held back, keeping the newest', () => {
    const { published, batch } = batching(3);
    for (let i = 0; i < 20; i++) batch.add(i);

    batch.flush();

    expect(published[0].length).toBeLessThan(6);
    expect(published[0].slice(-3)).toEqual([17, 18, 19]);
  });

  it('appends within the cap, dropping the oldest, from either side of the join', () => {
    expect(appendCapped([1, 2], [3], 4)).toEqual([1, 2, 3]);
    expect(appendCapped([1, 2, 3], [4, 5], 4)).toEqual([2, 3, 4, 5]);
    expect(appendCapped([1, 2], [3, 4, 5, 6, 7], 4)).toEqual([4, 5, 6, 7]);
  });
});
