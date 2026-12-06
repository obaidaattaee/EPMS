import { defineConfig, devices } from '@playwright/test';

// Runs against a running stack: Compose (web on :5173) or `pnpm dev` + the API. Tenant = subdomain.
const baseURL = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  // Golden PNGs are per platform: CI writes a missing Linux baseline (uploaded as an artifact to commit) and enforces existing ones.
  updateSnapshots: process.env.CI ? 'missing' : 'none',
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { baseURL, trace: 'retain-on-failure', screenshot: 'only-on-failure' },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } }],
});
