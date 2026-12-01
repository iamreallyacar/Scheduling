import { expect, test } from '@playwright/test';

const E2E_EMAIL = process.env.E2E_EMAIL ?? 'admin@plant.test';
const E2E_PASSWORD = process.env.E2E_PASSWORD ?? 'Admin-Pass-1!';

function isoDateDaysFromNow(days: number): string {
  const date = new Date(Date.now() + days * 24 * 60 * 60 * 1000);
  return date.toISOString().slice(0, 10);
}

test('smoke: sign in, create order, schedule ASAP, view on timeline, record progress', async ({ page }) => {
  const orderNo = `E2E-${String(Date.now())}`;
  const dueDate = isoDateDaysFromNow(14);
  const yesterday = isoDateDaysFromNow(-1);

  // 1. Sign in
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  await page.getByLabel('Email').fill(E2E_EMAIL);
  await page.getByLabel('Password').fill(E2E_PASSWORD);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Dashboard - Live' })).toBeVisible();

  // 2. Create order
  await page.getByRole('link', { name: 'Orders' }).click();
  await expect(page.getByRole('heading', { name: 'Orders' })).toBeVisible();
  await page.getByRole('button', { name: 'New order' }).click();

  const orderForm = page.getByRole('form', { name: 'New order' });
  await orderForm.getByLabel('Order number').fill(orderNo);
  await orderForm.getByLabel('Customer').fill('E2E Tire Co');
  const productSelect = orderForm.getByLabel('Product');
  const firstProductValue = await productSelect.locator('option').nth(1).getAttribute('value');
  expect(firstProductValue).toBeTruthy();
  await productSelect.selectOption(firstProductValue ?? '');
  await orderForm.getByLabel('Quantity').fill('20');
  await orderForm.getByLabel('Due date').fill(dueDate);
  await orderForm.getByRole('button', { name: 'Save' }).click();

  await expect(page.getByRole('heading', { name: `Order ${orderNo}` })).toBeVisible();

  // 3. Schedule as soon as possible
  await page.getByRole('button', { name: 'Schedule as soon as possible' }).click();
  const commitButton = page.getByRole('button', { name: 'Commit' });
  await expect(commitButton).toBeEnabled();
  await commitButton.click();
  await expect(commitButton).not.toBeVisible();

  // 4. See it on the timeline
  await page.getByRole('link', { name: 'Schedule' }).click();
  const timeline = page.getByRole('table', { name: 'Timeline' });
  await expect(timeline).toBeVisible();
  const orderBar = timeline.getByRole('button', { name: new RegExp(orderNo) }).first();
  await expect(orderBar).toBeVisible();

  // 5. Open the order from the timeline popover and record progress on the first lot
  await orderBar.click();
  await page.getByRole('link', { name: 'Open order' }).click();
  await expect(page.getByRole('heading', { name: `Order ${orderNo}` })).toBeVisible();

  await page.getByRole('button', { name: 'Progress...' }).first().click();
  const progressForm = page.getByRole('form', { name: new RegExp(`^Progress - Order ${orderNo}`) });
  await progressForm.getByLabel('Actual start').fill(`${yesterday}T08:00`);
  await progressForm.getByLabel('Actual end').fill(`${yesterday}T09:00`);
  await progressForm.getByRole('button', { name: 'Save progress' }).click();

  await expect(progressForm).not.toBeVisible();
  await expect(page.getByText(/^[1-9]\d*% completed$/)).toBeVisible();
});
