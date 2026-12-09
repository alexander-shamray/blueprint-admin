import { Page } from '@playwright/test';

/**
 * Answers each proxied `GET` whose url `url` matches with a 200 whose body `body` builds from the match, and passes
 * every other request on to the host: a spec's stand-in for a read the fakes keep no such state for.
 */
export async function answerProxiedGet(
  page: Page,
  url: RegExp,
  body: (match: RegExpExecArray) => unknown,
): Promise<void> {
  await page.route('**/api/proxy', async (route) => {
    const sent = route.request().postDataJSON() as { method?: string; url?: string; correlationId?: string };
    const match = sent.method === 'GET' ? url.exec(sent.url ?? '') : null;
    if (match === null) {
      await route.continue();
      return;
    }
    await route.fulfill({
      json: {
        outcome: 'responded',
        status: 200,
        headers: {},
        body: JSON.stringify(body(match)),
        bodyTruncated: false,
        bodyError: null,
        elapsedMs: 1,
        correlationId: sent.correlationId ?? null,
      },
    });
  });
}
