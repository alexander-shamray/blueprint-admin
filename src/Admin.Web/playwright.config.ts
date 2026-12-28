import { resolve } from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { MANIFEST_PORT, MANIFEST_URL, OFF_PORT, OFF_URL, PHONE_NAME, PHONE_PORT } from './e2e/hosts';

const url = 'http://127.0.0.1:5300';

export default defineConfig({
  testDir: './e2e',
  // Refuses to run against a reused host that is not in FakePlatform mode: the smoke wipes volumes.
  globalSetup: './e2e/global-setup.ts',
  timeout: 30_000,
  fullyParallel: false,
  // One worker: every spec file drives one FakePlatform host, and its ComposeGate refuses a second Compose-changing job
  // (Stack's Up, Down and Reset; Broker's Rebuild) with 409, so two files on two workers could fail each other.
  workers: 1,
  retries: process.env['CI'] ? 1 : 0,
  reporter: process.env['CI'] ? [['github'], ['html', { open: 'never' }]] : 'list',
  use: { baseURL: url, trace: 'retain-on-failure' },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: [
    {
      // The host serves the SPA from wwwroot, so `npm run build` must have run first.
      command: 'dotnet run --project ../Admin.Host --no-build -- --Admin:FakePlatform=true',
      cwd: __dirname,
      url: `${url}/api/config`,
      reuseExistingServer: !process.env['CI'],
      timeout: 120_000,
    },
    {
      // A second fake host with the assistant switched off (AI assistant design §9.1), for assistant-off.spec.ts.
      command: `dotnet run --project ../Admin.Host --no-build -- --Admin:FakePlatform=true --Admin:Port=${OFF_PORT} --Admin:Assistant:Provider=off`,
      cwd: __dirname,
      url: `${OFF_URL}/api/config`,
      reuseExistingServer: !process.env['CI'],
      timeout: 120_000,
    },
    {
      // A third fake host with the invented adopter's manifest (adopter manifest design §11), for manifest.spec.ts. The
      // path is absolute: a relative one resolves against the main checkout, as the clones do, not this worktree.
      command: [
        'dotnet run --project ../Admin.Host --no-build --',
        `--Admin:FakePlatform=true --Admin:Port=${MANIFEST_PORT}`,
        `--Admin:ServiceManifest=${resolve(__dirname, 'e2e', 'adopter-manifest.json')}`,
      ].join(' '),
      cwd: __dirname,
      url: `${MANIFEST_URL}/api/config`,
      reuseExistingServer: !process.env['CI'],
      timeout: 120_000,
    },
    {
      // A fourth fake host that answers a phone's name (spec §8), for phone.spec.ts. The setting is an environment
      // variable because the host reads it from nowhere else (`PhoneAccess.Variable`).
      command: `dotnet run --project ../Admin.Host --no-build -- --Admin:FakePlatform=true --Admin:Port=${PHONE_PORT}`,
      cwd: __dirname,
      env: { BLUEPRINT_Admin__PhoneHost: `${PHONE_NAME}:${PHONE_PORT}` },
      url: `http://127.0.0.1:${PHONE_PORT}/api/config`,
      reuseExistingServer: !process.env['CI'],
      timeout: 120_000,
    },
  ],
});
