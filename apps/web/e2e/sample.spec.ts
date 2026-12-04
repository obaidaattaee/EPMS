import { expect, test } from '@playwright/test';
import { prime, ready } from './helpers';

test('sample: create with toast, validation errors, EICAR rejected, clean file downloads, audit ok', async ({ page }) => {
  await prime(page, { user: 'u06' });
  await page.goto('/dev/sample');
  await ready(page);
  await expect(page.getByTestId('items-table')).toBeVisible();

  const code = `E2E-${Date.now().toString(36).toUpperCase()}`;
  await page.getByRole('textbox', { name: 'Code', exact: true }).fill(code);
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Playwright item');
  await page.getByRole('button', { name: 'Create' }).click();
  await expect(page.getByText('Item created')).toBeVisible();
  await expect(page.getByTestId('items-table')).toContainText(code);

  await page.getByRole('button', { name: 'Create' }).click();
  await expect(page.getByText("'Code' must not be empty.")).toBeVisible();

  await page.getByRole('button', { name: 'Upload EICAR test file' }).click();
  await expect(page.getByTestId('file-status')).toHaveAttribute('data-status', 'rejected', { timeout: 30_000 });
  await expect(page.getByTestId('file-status').getByRole('link')).toHaveCount(0);

  await page.getByTestId('file-input').setInputFiles({ name: 'policy.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n% e2e\n%%EOF') });
  await expect(page.getByTestId('file-status')).toHaveAttribute('data-status', 'clean', { timeout: 30_000 });
  const href = await page.getByTestId('file-status').getByRole('link').getAttribute('href');
  const res = await page.request.get(href!);
  expect(res.status()).toBe(200);
  expect((await res.body()).toString()).toContain('%PDF-1.4');

  await page.getByRole('button', { name: 'Verify chain' }).click();
  await expect(page.getByTestId('audit-result')).toContainText('Chain intact');
});
