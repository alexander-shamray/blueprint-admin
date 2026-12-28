import { Page, Playwright } from '@playwright/test';
import { expect, test } from './fixtures';
import { PHONE_NAME, PHONE_PORT, PHONE_URL } from './hosts';

// The page at the phone's address (spec §8), over the host's real refusals: the browser is told the invented name is
// this machine, and sends the header `tailscale serve` adds, without which the host answers nothing by that name.
test.use({
  baseURL: PHONE_URL,
  extraHTTPHeaders: { 'X-Forwarded-Proto': 'https' },
  launchOptions: { args: [`--host-resolver-rules=MAP ${PHONE_NAME} 127.0.0.1`] },
  viewport: { width: 390, height: 844 },
  hasTouch: true,
  isMobile: true,
});

/** Starts a job that does not end, as the workstation's own page would: by loopback, with no proxy's header. */
async function followLogs(playwright: Playwright): Promise<() => Promise<void>> {
  const workstation = await playwright.request.newContext({
    baseURL: `http://127.0.0.1:${PHONE_PORT}`,
    extraHTTPHeaders: {},
  });
  const started = await workstation.post('/api/logs/follow', { data: { services: [] } });
  expect(started.ok()).toBe(true);
  const { id } = (await started.json()) as { id: string };
  return async () => {
    await workstation.post(`/api/logs/follow/${id}/stop`);
    await workstation.dispose();
  };
}

async function openPhone(page: Page): Promise<void> {
  await page.goto('/');
  await expect(page.locator('app-queues-widget tbody tr').first()).toBeVisible();
  for (const folded of await page.locator('details > summary').all()) await folded.click();
  await expect(page.locator('app-compose-services-widget tbody tr').first()).toBeVisible();
  await expect(page.locator('app-map-widget .service').first()).toBeVisible();
}

const pageOverflow = (page: Page): Promise<number> =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

const columns = (page: Page): Promise<number> =>
  page.locator('.phone main').evaluate((e) => getComputedStyle(e).gridTemplateColumns.split(' ').length);

test('the phone reads the platform, and the page asks for nothing the host refuses it', async ({
  page,
  playwright,
}) => {
  const refused: string[] = [];
  page.on('response', (r) => {
    if (r.status() >= 400) refused.push(`${r.status()} ${new URL(r.url()).pathname}`);
  });
  const stop = await followLogs(playwright);
  try {
    await openPhone(page);
    await expect(page.locator('.view-only')).toHaveCount(1);
    await expect(page.locator('app-phone-jobs .jobs button').first()).toContainText('logs -f');
    await expect(page.locator('app-phone-jobs [role=log]')).toContainText('gateway');

    await page.getByRole('textbox', { name: 'Correlation id' }).fill('fake-corr-0001');
    await page.getByRole('button', { name: 'Trace' }).click();
    await expect(page.locator('app-trace-widget table.timeline tbody tr').first()).toBeVisible();
    // Grafana is the workstation's own loopback, which a phone cannot open.
    await expect(page.locator('app-trace-widget a.explore')).toHaveCount(0);
  } finally {
    await stop();
  }
  expect(refused).toEqual([]);
});

for (const width of [360, 430]) {
  test(`at ${width} px it is one column that never scrolls sideways, with targets a finger hits`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await openPhone(page);

    expect(await columns(page)).toBe(1);
    expect(await pageOverflow(page)).toBe(0);
    const targets = page.locator('.phone').locator('button, input, select, summary, a');
    const small = await targets.evaluateAll((all) =>
      all
        .map((e) => ({ text: e.textContent?.trim(), box: e.getBoundingClientRect() }))
        .filter(({ box }) => box.width > 0 && (box.width < 44 || box.height < 44))
        .map(({ text, box }) => `${text}: ${box.width}x${box.height}`),
    );
    expect(await targets.count()).toBeGreaterThan(0);
    expect(small).toEqual([]);
  });
}

test('it can be installed as an app: a manifest the browser accepts, its icons, and the theme on the title bar', async ({
  page,
}) => {
  await page.goto('/');
  await expect(page).toHaveTitle('blueprint-admin');

  const devtools = await page.context().newCDPSession(page);
  const { data, errors } = await devtools.send('Page.getAppManifest');
  expect(errors).toEqual([]);
  const manifest = JSON.parse(data ?? '') as {
    display: string;
    start_url: string;
    scope: string;
    icons: { src: string; sizes: string; purpose: string }[];
  };
  expect(manifest).toMatchObject({ display: 'standalone', start_url: '/', scope: '/' });
  expect(manifest.icons.map((i) => `${i.sizes} ${i.purpose}`)).toEqual([
    '192x192 any',
    '512x512 any',
    '512x512 maskable',
  ]);

  const apple = await page.locator('link[rel=apple-touch-icon]').getAttribute('href');
  const sizes = await page.evaluate(
    (sources) =>
      Promise.all(
        sources.map(async (src) => {
          const image = new Image();
          image.src = src;
          await image.decode();
          return `${image.naturalWidth}x${image.naturalHeight}`;
        }),
      ),
    [...manifest.icons.map((i) => i.src), apple!],
  );
  expect(sizes).toEqual([...manifest.icons.map((i) => i.sizes), '180x180']);

  // The colours are copies of the page's own surface, which a change of theme.scss would leave behind.
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    const { bar, surface } = await page.evaluate((scheme) => {
      const probe = document.createElement('i');
      probe.style.color = document.querySelector<HTMLMetaElement>(`meta[name=theme-color][media*=${scheme}]`)!.content;
      document.body.append(probe);
      return { bar: getComputedStyle(probe).color, surface: getComputedStyle(document.body).backgroundColor };
    }, colorScheme);
    expect(bar).toBe(surface);
  }
});

test('with the connection lost it says since when what it shows stands, and reads again by itself', async ({
  page,
  context,
}) => {
  await page.goto('/');
  await expect(page.locator('app-reachability-widget .reachability').first()).toBeVisible();
  const offline = page.locator('.offline');
  await expect(offline).toHaveCount(0);

  await context.setOffline(true);
  await expect(offline).toContainText('What is shown stands as of');
  await expect(page.locator('app-reachability-widget .reachability').first()).toBeVisible();
  await page.locator('#phone-map').scrollIntoViewIfNeeded();
  await expect(offline).toBeInViewport();
  expect(await pageOverflow(page)).toBe(0);

  await context.setOffline(false);
  await expect(offline).toHaveCount(0);
});

test('a foldable opened gets two columns', async ({ page }) => {
  await page.setViewportSize({ width: 720, height: 800 });
  await openPhone(page);

  expect(await columns(page)).toBe(2);
  expect(await pageOverflow(page)).toBe(0);
});
