import { firstValueFrom } from 'rxjs';
import { ApiOperation, Identity, ProxyResult } from '../../core/host/host-types';
import { buildUrl } from '../api/request-builder';
import { ScenarioCalls, describe } from './scenario-calls';
import { StepKey, stepCorrelationId } from './scenario-run';

/** What the BFF's `POST /bff/v1/product-images` returns: the pre-signed URL, the headers it signed, and the key to publish with. */
export interface ImageUpload {
  uploadUrl: string;
  headers: Record<string, string>;
  key: string;
}

/**
 * The upload the BFF issued (blueprint-backend `ProductImageUpload`), or null for a body that is not one, so
 * a malformed answer stops the run at the step that produced it instead of PUTting to nowhere.
 */
export function uploadFrom(body: string): ImageUpload | null {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return null;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return null;
  const { uploadUrl, headers, key } = parsed as Record<string, unknown>;
  if (typeof uploadUrl !== 'string' || typeof key !== 'string' || !uploadUrl || !key) return null;
  const signed: Record<string, string> = {};
  if (headers && typeof headers === 'object' && !Array.isArray(headers)) {
    for (const [name, value] of Object.entries(headers)) {
      if (typeof value === 'string') signed[name] = value;
    }
  }
  return { uploadUrl, headers: signed, key };
}

/** The `thumbnailUrl` of a product read, or null where the product carries none (it has no image). */
export function thumbnailFrom(body: string): string | null {
  try {
    const parsed: unknown = JSON.parse(body);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return null;
    const url = (parsed as Record<string, unknown>)['thumbnailUrl'];
    return typeof url === 'string' && url ? url : null;
  } catch {
    return null;
  }
}

/** One response header's first value, found without regard to case, as HTTP names ignore it. */
export function headerOf(headers: Record<string, string[]>, name: string): string | null {
  const found = Object.entries(headers).find(([key]) => key.toLowerCase() === name.toLowerCase());
  return found?.[1][0] ?? null;
}

/**
 * What a buyer's browser needs of the stored image: the edge answered, said it is an image, and set `nosniff`, which
 * the store does not and the edge must (blueprint-backend `deploy/compose/object-store/edge.conf`). Null is a pass;
 * otherwise the reason it is not one.
 */
export function imageFault(status: number, headers: Record<string, string[]>): string | null {
  if (status < 200 || status >= 300) return $localize`The edge answered ${status}:status:, not the image.`;
  const type = headerOf(headers, 'Content-Type');
  if (!type?.toLowerCase().startsWith('image/')) {
    return type === null
      ? $localize`The edge served no content type, not an image.`
      : $localize`The edge served ${type}:type:, not an image.`;
  }
  if (headerOf(headers, 'X-Content-Type-Options')?.toLowerCase() !== 'nosniff') {
    return $localize`The edge did not set X-Content-Type-Options: nosniff.`;
  }
  return null;
}

/**
 * run-locally.md's "Attach a product image by hand", first two calls: ask the BFF for a pre-signed PUT, then PUT the
 * image to the store. Resolves to the key to publish with, and to null once a failure has been recorded on the step.
 * The second call is the host's (`POST /api/product-images/upload`), because the proxy's body is text and the image is not.
 */
export async function uploadImage(
  calls: ScenarioCalls,
  operation: ApiOperation,
  run: string,
  identity: Identity,
): Promise<string | null> {
  if (calls.cancelled) return null;

  const key: StepKey = 'upload';
  const correlationId = stepCorrelationId(run, key);
  const url = buildUrl(operation.url, {}, {});
  calls.patch(key, { state: 'running', correlationId, request: `${operation.method} ${url}` });

  const issued = await calls.exchange(key, operation.method, url, operation.exampleBody ?? '', identity, correlationId);
  if (issued === null) return null;
  if (issued.status < 200 || issued.status >= 300) {
    calls.patch(key, {
      state: 'failed',
      status: issued.status,
      body: issued.body,
      detail: $localize`Answered ${issued.status}:status:.`,
    });
    return null;
  }
  const signed = uploadFrom(issued.body);
  if (signed === null) {
    calls.patch(key, {
      state: 'failed',
      status: issued.status,
      body: issued.body,
      detail: $localize`Answered ${issued.status}:status:, but not with the upload URL and key the next steps need.`,
    });
    return null;
  }

  // The query carries the signature: it is long, expires in minutes and says nothing a reader needs.
  const target = signed.uploadUrl.split('?')[0];
  calls.patch(key, { request: `PUT ${target}`, detail: $localize`Signed; sending the image to the store.` });
  let put: ProxyResult;
  try {
    put = await firstValueFrom(calls.host.uploadProductImage({ uploadUrl: signed.uploadUrl, headers: signed.headers }));
  } catch (e: unknown) {
    calls.patch(key, { state: 'failed', status: null, body: null, detail: describe(e) });
    return null;
  }
  if (put.outcome === 'unreached') {
    calls.patch(key, {
      state: 'failed',
      status: null,
      body: null,
      detail: $localize`No answer from the object store: ${put.error}:error:`,
    });
    return null;
  }
  if (put.outcome !== 'responded') {
    calls.patch(key, { state: 'failed', status: put.status, body: put.body, detail: $localize`Refused.` });
    return null;
  }
  if (put.status < 200 || put.status >= 300) {
    calls.patch(key, {
      state: 'failed',
      status: put.status,
      body: put.body,
      detail: $localize`The store answered ${put.status}:status: to the PUT.`,
    });
    return null;
  }

  calls.patch(key, {
    state: 'ok',
    status: issued.status,
    body: issued.body,
    detail: $localize`Signed ${signed.key}:key:, and the store answered ${put.status}:status: to the PUT.`,
  });
  return signed.key;
}

/**
 * The last two calls of the same paragraph: read the product back, and fetch its `thumbnailUrl` from the edge. A product with
 * no thumbnail means the publish dropped the image; an edge that answers anything but an image with `nosniff` is a store
 * a buyer would see broken, which is what this step exists to fail on.
 */
export async function checkThumbnail(
  calls: ScenarioCalls,
  operation: ApiOperation,
  run: string,
  identity: Identity,
  productId: string,
): Promise<boolean> {
  if (calls.cancelled) return false;

  const key: StepKey = 'thumbnail';
  const correlationId = stepCorrelationId(run, key);
  const path = { [operation.pathParameters[0]?.name ?? 'id']: productId };
  const url = buildUrl(operation.url, path, {});
  calls.patch(key, { state: 'running', correlationId, request: `${operation.method} ${url}` });

  const read = await calls.exchange(key, operation.method, url, '', identity, correlationId);
  if (read === null) return false;
  if (read.status < 200 || read.status >= 300) {
    calls.patch(key, {
      state: 'failed',
      status: read.status,
      body: read.body,
      detail: $localize`Answered ${read.status}:status:.`,
    });
    return false;
  }
  const thumbnail = thumbnailFrom(read.body);
  if (thumbnail === null) {
    calls.patch(key, {
      state: 'failed',
      status: read.status,
      body: read.body,
      detail: $localize`The product has no thumbnailUrl, so the image did not attach.`,
    });
    return false;
  }

  calls.patch(key, {
    request: `HEAD ${thumbnail}`,
    detail: $localize`Read the product; asking the edge for its image.`,
  });
  let head: ProxyResult;
  try {
    // Anonymous, as a buyer's browser is: the edge serves products/ to anyone (blueprint-backend edge.conf).
    head = await firstValueFrom(
      calls.host.proxy({
        method: 'HEAD',
        url: thumbnail,
        headers: {},
        body: null,
        identity: null,
        correlationId,
      }),
    );
  } catch (e: unknown) {
    // The proxy sends only to the configured surfaces and answers 400 for any other, so a thumbnail on another
    // origin than Admin:ImageEdgeUrl is refused; any other failure is not that, and gets no such hint.
    const refused = (e as { status?: number } | null)?.status === 400;
    calls.patch(key, {
      state: 'failed',
      status: null,
      body: read.body,
      detail: refused
        ? $localize`${describe(e)}:error: (the thumbnail's origin must be the one Admin:ImageEdgeUrl names)`
        : describe(e),
    });
    return false;
  }
  if (head.outcome !== 'responded') {
    calls.patch(key, {
      state: 'failed',
      status: null,
      body: null,
      detail:
        head.outcome === 'unreached'
          ? $localize`No answer from the edge: ${head.error}:error:`
          : $localize`Refused: ${head.status}:status:.`,
    });
    return false;
  }

  const fault = imageFault(head.status, head.headers);
  calls.patch(key, {
    state: fault === null ? 'ok' : 'failed',
    status: head.status,
    body: read.body,
    detail: fault ?? $localize`The edge answered ${head.status}:status: with an image and nosniff.`,
  });
  return fault === null;
}
