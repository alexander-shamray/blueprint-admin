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
