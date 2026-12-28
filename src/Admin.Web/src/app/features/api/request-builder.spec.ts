import { buildUrl, parseHeaders, pretty, withFreshCommandId, withPathValues } from './request-builder';

describe('request-builder', () => {
  it('fills path placeholders encoded and appends only non-empty query values', () => {
    expect(buildUrl('http://localhost:5000/api/v1/orders/{id}/cancel', { id: 'a b' }, {})).toBe(
      'http://localhost:5000/api/v1/orders/a%20b/cancel',
    );
    expect(buildUrl('http://localhost:5000/api/v1/catalog/products/', {}, { cursor: '', limit: '5' })).toBe(
      'http://localhost:5000/api/v1/catalog/products/?limit=5',
    );
  });

  it('fills a body placeholder from the path values as a JSON string, and leaves one with no value in place', () => {
    const body = '{"Path":{"Matchers":[{"Pattern":"/v1/shipments/crr_SIM-STRANGE-{orderId}/events"}]}}';

    expect(JSON.parse(withPathValues(body, { orderId: 'ab-12' })).Path.Matchers[0].Pattern).toBe(
      '/v1/shipments/crr_SIM-STRANGE-ab-12/events',
    );
    expect(JSON.parse(withPathValues(body, { orderId: 'a"b\\c$&' })).Path.Matchers[0].Pattern).toBe(
      '/v1/shipments/crr_SIM-STRANGE-a"b\\c$&/events',
    );
    expect(withPathValues(body, {})).toBe(body);
    expect(withPathValues(body, { id: 'x' })).toBe(body);
    expect(withPathValues('{"a":1}', { orderId: 'x' })).toBe('{"a":1}');
    expect(withPathValues('{"note":"{constructor} {toString}"}', { orderId: 'x' })).toBe(
      '{"note":"{constructor} {toString}"}',
    );
  });

  it('leaves an unfilled placeholder in place so the platform answers for it', () => {
    expect(buildUrl('http://h/{id}', {}, {})).toBe('http://h/{id}');
  });

  it('parses one Name: value header per line and reports the lines that are not headers', () => {
    expect(parseHeaders('Accept: application/json\n\n  X-Thing:  a:b  \nnonsense')).toEqual({
      headers: { Accept: 'application/json', 'X-Thing': 'a:b' },
      invalid: ['nonsense'],
    });
  });

  it('reports a header line whose name repeats an earlier one ignoring case', () => {
    expect(parseHeaders('Content-Type: text/plain\ncontent-type: application/json')).toEqual({
      headers: { 'Content-Type': 'text/plain' },
      invalid: ['content-type: application/json'],
    });
  });

  it('replaces commandId in a JSON object body and leaves anything else untouched', () => {
    expect(withFreshCommandId('{"commandId":"0","name":"x"}', 'new-id')).toBe('{"commandId":"new-id","name":"x"}');
    expect(withFreshCommandId('{"name":"x"}', 'new-id')).toBe('{"name":"x"}');
    expect(withFreshCommandId('not json', 'new-id')).toBe('not json');
    expect(withFreshCommandId('[{"commandId":"0"}]', 'new-id')).toBe('[{"commandId":"0"}]');
  });

  it('replaces commandId without rewriting the rest: big numbers, escapes, repeated keys and spacing stay as typed', () => {
    expect(
      withFreshCommandId(
        '{ "n": 90071992547409931, "a":1.50,"a":2,\n\t"line":{"commandId":"kept"}, "s":"caf\\u00e9 \\"commandId\\":,}",' +
          '"commandId" : {"x":[1,2]} , "command\\u0049d":null }',
        'new-id',
      ),
    ).toBe(
      '{ "n": 90071992547409931, "a":1.50,"a":2,\n\t"line":{"commandId":"kept"}, "s":"caf\\u00e9 \\"commandId\\":,}",' +
        '"commandId" : "new-id" , "command\\u0049d":"new-id" }',
    );
  });

  it('pretty-prints JSON and returns other text as-is', () => {
    expect(pretty('{"a":1}')).toBe('{\n  "a": 1\n}');
    expect(pretty('<html>')).toBe('<html>');
    expect(pretty('')).toBe('');
  });

  it('pretty-printing re-indents without rewriting a value: big numbers, escapes and repeated keys stay as sent', () => {
    expect(
      pretty(
        '{"id":90071992547409931,"n":1.50,"s":"caf\\u00e9 \\"q\\" {,:}","a":1,"a":2,"e":[],"o":{ },"l":[true,null]}',
      ),
    ).toBe(
      '{\n  "id": 90071992547409931,\n  "n": 1.50,\n  "s": "caf\\u00e9 \\"q\\" {,:}",\n  "a": 1,\n  "a": 2,\n  "e": [],\n  "o": {},\n  "l": [\n    true,\n    null\n  ]\n}',
    );
    expect(pretty('"just a string"')).toBe('"just a string"');
    const deep = '['.repeat(3000) + ']'.repeat(3000);
    expect(pretty(deep)).toBe(deep);
    const nested = '['.repeat(20) + '1,2' + ']'.repeat(20);
    expect(pretty(nested)).toContain('\n' + '  '.repeat(20) + '1,');
    expect(pretty('{"a":')).toBe('{"a":');
  });
});
