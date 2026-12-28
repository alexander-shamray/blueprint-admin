import { ProxyResult } from '../../core/host/host-types';

/** Fills `{name}` placeholders (URL-encoded) and appends the query values that are not empty. */
export function buildUrl(template: string, path: Record<string, string>, query: Record<string, string>): string {
  const filled = template.replace(/\{([^}]+)\}/g, (whole, name: string) =>
    path[name] ? encodeURIComponent(path[name]) : whole,
  );
  const search = new URLSearchParams(Object.entries(query).filter(([, value]) => value !== ''));
  const qs = search.toString();
  return qs ? `${filled}${filled.includes('?') ? '&' : '?'}${qs}` : filled;
}

/**
 * Fills the `{name}` placeholders of a body from the path values the operation declares, as the URL's are, so an example
 * that names a path of its own order's (the carrier feed filter) can be sent from the page. The value goes into the JSON
 * text as a string's content; a placeholder with no value, or no declared name, stays in place.
 */
export function withPathValues(body: string, path: Record<string, string>): string {
  return body.replace(/\{([^{}"]+)\}/g, (whole, name: string) =>
    Object.hasOwn(path, name) && path[name] ? JSON.stringify(path[name]).slice(1, -1) : whole,
  );
}

/**
 * One `Name: value` per line; blank lines are skipped. Any other line is reported, and so is a line
 * whose name repeats an earlier one ignoring case (the host refuses the pair).
 */
export function parseHeaders(text: string): { headers: Record<string, string>; invalid: string[] } {
  const headers: Record<string, string> = {};
  const invalid: string[] = [];
  const seen = new Set<string>();
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    if (!line) continue;
    const colon = line.indexOf(':');
    const name = line.slice(0, colon).trim();
    if (colon <= 0 || seen.has(name.toLowerCase())) {
      invalid.push(line);
      continue;
    }
    seen.add(name.toLowerCase());
    headers[name] = line.slice(colon + 1).trim();
  }
  return { headers, invalid };
}

/** A JSON text's strings and punctuation; what lies between two of them is a number, a literal or whitespace. */
const JSON_TOKEN = /"[^"\\]*(?:\\.[^"\\]*)*"|[{}[\],:]/g;

/**
 * The platform keys idempotency on `commandId` (Common.Application IdempotencyBehavior), so a
 * resend with the same one is the same intent. Each Send is a new intent (spec §6). Only the value of the
 * object's own `commandId` changes: the rest is sent as typed, for `reindent`'s reason.
 */
export function withFreshCommandId(body: string, uuid: string): string {
  try {
    JSON.parse(body);
  } catch {
    return body;
  }
  let out = '';
  let copied = 0;
  let depth = 0;
  let last = '';
  let valueAt = -1;
  for (const { 0: token, index } of body.matchAll(JSON_TOKEN)) {
    if (depth === 1 && valueAt >= 0 && (token === ',' || token === '}')) {
      const value = body.slice(valueAt, index);
      const start = valueAt + value.length - value.trimStart().length;
      out += body.slice(copied, start) + JSON.stringify(uuid);
      copied = valueAt + value.trimEnd().length;
      valueAt = -1;
    }
    if (depth === 1 && token === ':' && JSON.parse(last) === 'commandId') valueAt = index + 1;
    if (token === '{' || token === '[') depth++;
    else if (token === '}' || token === ']') depth--;
    last = token;
  }
  return out + body.slice(copied);
}

export function pretty(body: string): string {
  try {
    JSON.parse(body);
  } catch {
    return body;
  }
  return reindent(body);
}

/**
 * Two-space indentation laid over the body's own tokens. Only whitespace between tokens changes: a
 * parse-and-stringify round trip would round large integers, rewrite escapes and drop repeated keys,
 * and the response pane shows what the platform sent (spec §9).
 */
function reindent(json: string): string {
  // Indentation grows with depth, so deep nesting can multiply the size; past this the body is shown as sent.
  const budget = Math.max(json.length * 8, 1 << 20);
  let out = '';
  let depth = 0;
  let inString = false;
  const newline = () => '\n' + '  '.repeat(depth);
  for (let i = 0; i < json.length; i++) {
    const c = json[i];
    if (inString) {
      out += c;
      if (c === '\\') out += json[++i];
      else if (c === '"') inString = false;
      continue;
    }
    if (c === ' ' || c === '\t' || c === '\n' || c === '\r') continue;
    if (c === '"') {
      inString = true;
      out += c;
    } else if (c === '{' || c === '[') {
      const close = c === '{' ? '}' : ']';
      let j = i + 1;
      while (/\s/.test(json[j])) j++;
      if (json[j] === close) {
        out += c + close;
        i = j;
      } else {
        depth++;
        out += c + newline();
      }
    } else if (c === '}' || c === ']') {
      depth--;
      out += newline() + c;
    } else if (c === ',') {
      out += ',' + newline();
    } else if (c === ':') {
      out += ': ';
    } else {
      out += c;
    }
    if (out.length > budget) return json;
  }
  return out;
}

const CREDENTIAL_HEADERS = new Set(['authorization', 'proxy-authorization', 'cookie']);

/** The header lines without credential headers, which history does not keep. */
export function withoutCredentialLines(text: string): string {
  return text
    .split('\n')
    .filter((line) => !CREDENTIAL_HEADERS.has(line.slice(0, line.indexOf(':')).trim().toLowerCase()))
    .join('\n');
}

/** The headers without credential headers, which history does not keep. */
export function withoutCredentialHeaders(headers: Record<string, string>): Record<string, string> {
  return Object.fromEntries(Object.entries(headers).filter(([name]) => !CREDENTIAL_HEADERS.has(name.toLowerCase())));
}

/** The result without the cookies it set, for history; the live response pane keeps them. */
export function withoutSetCookie(result: ProxyResult): ProxyResult {
  if (result.outcome !== 'responded') return result;
  return {
    ...result,
    headers: Object.fromEntries(Object.entries(result.headers).filter(([name]) => name.toLowerCase() !== 'set-cookie')),
  };
}
