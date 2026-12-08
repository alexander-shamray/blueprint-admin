const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * The id a publish or a place-order answered with. Both return `Result<Guid>` through
 * `ToHttpResult`, which the platform writes as a bare JSON string holding a Guid; anything else is
 * not read as one, so a malformed answer stops at the step that produced it.
 */
export function idFrom(body: string): string | null {
  try {
    const parsed: unknown = JSON.parse(body);
    return typeof parsed === 'string' && GUID.test(parsed) ? parsed : null;
  } catch {
    return null;
  }
}

/**
 * A JSON object body with `name` set to `value`; a body that is not a JSON object is returned as it
 * was. The scripts set only what run-locally.md names as the cause: the publish's `amount`, the
 * stock write's `onHand`.
 */
export function withField(body: string, name: string, value: number | string): string {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return body;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return body;
  return JSON.stringify({ ...(parsed as Record<string, unknown>), [name]: value }, null, 2);
}

/** Whether the body is a JSON object that carries `name` equal to `value`: what `withField` sets, or declined to. */
export function hasField(body: string, name: string, value: number | string): boolean {
  try {
    const parsed: unknown = JSON.parse(body);
    return (
      !!parsed &&
      typeof parsed === 'object' &&
      !Array.isArray(parsed) &&
      (parsed as Record<string, unknown>)[name] === value
    );
  } catch {
    return false;
  }
}

/**
 * The example body with every `productId` under its `lines` or `items` set to the product just
 * published: run-locally.md's zero Guid stands for "a product id you have". A body that is not a
 * JSON object is returned as it was.
 */
export function withProductId(body: string, productId: string): string {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return body;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return body;
  const object = parsed as Record<string, unknown>;
  const result: Record<string, unknown> = { ...object };
  for (const key of ['lines', 'items']) {
    const list = object[key];
    if (Array.isArray(list)) {
      result[key] = list.map((line: unknown) =>
        line && typeof line === 'object' && !Array.isArray(line) && 'productId' in line ? { ...line, productId } : line,
      );
    }
  }
  return JSON.stringify(result, null, 2);
}

/**
 * The example order body with the delivery postal code set to `code`, which scripts the carrier (run-locally.md). A
 * body with no `shippingAddress` object is returned as it was, so the run invents no address. A `marker` goes into
 * `line1`, which reaches the carrier's request log whole, so `withCarrierCode` can ask for this run's bookings alone.
 */
export function withShippingPostalCode(body: string, code: string, marker?: string): string {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return body;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return body;
  const object = parsed as Record<string, unknown>;
  const address = object['shippingAddress'];
  if (!address || typeof address !== 'object' || Array.isArray(address)) return body;
  const line1 = (address as Record<string, unknown>)['line1'];
  const marked = marker === undefined ? {} : { line1: `${typeof line1 === 'string' ? line1 : ''} ${marker}`.trim() };
  return JSON.stringify({ ...object, shippingAddress: { ...address, postalCode: code, ...marked } }, null, 2);
}

/** Whether the body's `shippingAddress.postalCode` is `code`: what `withShippingPostalCode` sets, or declined to. */
export function hasShippingPostalCode(body: string, code: string): boolean {
  try {
    const parsed: unknown = JSON.parse(body);
    const address = (parsed as Record<string, unknown> | null)?.['shippingAddress'];
    return (
      !!address &&
      typeof address === 'object' &&
      !Array.isArray(address) &&
      (address as Record<string, unknown>)['postalCode'] === code
    );
  } catch {
    return false;
  }
}

/**
 * The simulator's booking filter with its pattern set to `code`, where run-locally.md's request names `SIM-DOWN`. With
 * the `marker` that `withShippingPostalCode` put in the address both must match, so the answer is this run's bookings
 * and does not grow with the journal. A body that is not the filter is returned as it was.
 */
export function withCarrierCode(body: string, code: string, marker?: string): string {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return body;
  }
  const filter = parsed as {
    Body?: { MatchOperator?: string; Matchers?: { Name?: unknown; Pattern?: unknown }[] };
  } | null;
  const matcher = filter?.Body?.Matchers?.[0];
  if (!filter?.Body?.Matchers || !matcher || typeof matcher.Pattern !== 'string') return body;
  matcher.Pattern = `*${code}*`;
  if (marker !== undefined) {
    filter.Body.MatchOperator = 'And';
    filter.Body.Matchers.push({ Name: matcher.Name, Pattern: `*${marker}*` });
  }
  return JSON.stringify(filter, null, 2);
}

/**
 * The simulator's feed filter with the order's id put where the example body holds `{orderId}`: a `SIM-STRANGE`
 * booking serves its feed at `crr_SIM-STRANGE-<orderId>`, so the answer is this order's polls and does not grow with
 * the journal. A body that is not the filter, or has no `{orderId}`, is returned as it was.
 */
export function withFeedOrder(body: string, orderId: string): string {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return body;
  }
  const filter = parsed as { Path?: { Matchers?: { Pattern?: unknown }[] } } | null;
  const matcher = filter?.Path?.Matchers?.[0];
  if (!matcher || typeof matcher.Pattern !== 'string' || !matcher.Pattern.includes('{orderId}')) return body;
  matcher.Pattern = matcher.Pattern.replace('{orderId}', () => orderId);
  return JSON.stringify(filter, null, 2);
}
