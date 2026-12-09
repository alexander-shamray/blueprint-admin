import { processText, processWord, sinceText, waitsForText } from './scenario-processes';

// A manifest process's read, as the strip reads it (adopter manifest design §6.1, §11): the shape blueprint-backend's
// ProcessState serialises to, camel-cased as every service's JSON is.
describe('processWord', () => {
  const answer = (members: Record<string, unknown>): string =>
    JSON.stringify({
      process: 'points-award',
      id: '0199a1b2-0000-7000-8000-0000000000aa',
      state: 'AwaitingLedger',
      since: '2026-10-05T12:00:03+00:00',
      waitsFor: ['ledger.posted', 'member.verified'],
      ...members,
    });

  it('reads a state, when it was entered by the platform, and what it is owed', () => {
    const word = processWord('points-award', 200, answer({}));

    expect(word).toEqual({
      kind: 'state',
      state: 'AwaitingLedger',
      since: '2026-10-05T12:00:03+00:00',
      waitsFor: ['ledger.posted', 'member.verified'],
    });
    expect(processText(word)).toBe('AwaitingLedger');
    expect(sinceText(word)).toBe("2026-10-05T12:00:03+00:00 (the platform's clock)");
    expect(waitsForText(word)).toBe('ledger.posted, member.verified');
  });

  it('says a null since is unknown, never the console’s time', () => {
    const word = processWord('points-award', 200, answer({ since: null }));

    expect(word).toEqual({
      kind: 'state',
      state: 'AwaitingLedger',
      since: null,
      waitsFor: ['ledger.posted', 'member.verified'],
    });
    expect(sinceText(word)).toBe('unknown (the service does not say)');
  });

  it('says an instance owed nothing is waiting for nothing', () => {
    expect(waitsForText(processWord('points-award', 200, answer({ waitsFor: [] })))).toBe('nothing');
  });

  it('ignores the members a service adds beside the shared ones', () => {
    expect(processWord('points-award', 200, answer({ points: 40, currentState: 'Other' }))).toMatchObject({
      kind: 'state',
      state: 'AwaitingLedger',
    });
  });

  it('reads a 404 as no instance kept, a finished one and an unknown id alike', () => {
    const word = processWord('points-award', 404, '{"title":"Not Found","status":404}');

    expect(word).toEqual({ kind: 'none' });
    expect(processText(word)).toBe('no instance kept (one its service removed on finishing, or an id it never saw)');
    expect(sinceText(word)).toBe('');
    expect(waitsForText(word)).toBe('');
  });

  it('reads an answer for another process as unreadable, naming the process it answered for', () => {
    const word = processWord('points-award', 200, answer({ process: 'OrderFulfilment' }));

    expect(word).toEqual({ kind: 'unreadable', status: 200, named: 'OrderFulfilment' });
    expect(processText(word)).toBe('unreadable (answered for the process OrderFulfilment)');
  });

  it.each([401, 403, 500])('reads a %i as unreadable, as the service or gateway answered it', (status) => {
    const word = processWord('points-award', status, '');

    expect(word).toEqual({ kind: 'unreadable', status });
    expect(processText(word)).toBe(`unreadable (answered ${status})`);
  });

  it.each([
    ['not JSON', 'not json'],
    ['an array', '[]'],
    ['no state', answer({ state: undefined })],
    ['no id', answer({ id: undefined })],
    ['a since that is no string', answer({ since: 12 })],
    ['a since left out', answer({ since: undefined })],
    ['waitsFor that is no list', answer({ waitsFor: 'ledger.posted' })],
    ['waitsFor with a number', answer({ waitsFor: [1] })],
  ])('reads a body with %s as unreadable, never a state', (_, body) => {
    expect(processWord('points-award', 200, body)).toEqual({ kind: 'unreadable', status: 200 });
  });

  it('says no answer at all as such', () => {
    expect(processText({ kind: 'unreadable', status: null })).toBe('unreadable (no answer)');
  });
});
