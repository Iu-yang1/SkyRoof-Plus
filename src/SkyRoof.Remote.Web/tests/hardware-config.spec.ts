import { expect, test } from '@playwright/test';

test('hardware settings save to the selected station and reject a stale edit', async ({ page }) => {
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();
  await page.getByLabel('Open workspace panel').selectOption('hardware');
  const panel = page.locator('section.panel').filter({ hasText: 'Persistent hardware configuration' });
  await panel.getByRole('button', { name: 'LOAD HARDWARE CONFIG' }).click();
  await expect(panel.getByText('Saved configuration loaded.')).toBeVisible();
  await panel.getByLabel('Hardware field').selectOption({ label: 'Device · SKYROOF_CAT_PORT' });
  await expect(panel.getByLabel('Hardware value')).toHaveValue('4532');
  await panel.getByLabel('Hardware value').fill('4534');
  await panel.getByRole('button', { name: 'SAVE HARDWARE VALUE' }).click();
  await expect(panel.getByText('Saved. Restart the station service to apply; live hardware has not changed.')).toBeVisible();
  const response = await page.request.get('http://127.0.0.1:8076/api/v1/admin/hardware/');
  expect(response.ok()).toBeTruthy();
  const snapshot = await response.json();
  expect(snapshot.fields.find((field: { key: string }) => field.key === 'SKYROOF_CAT_PORT').value).toBe('4534');
  const change = await page.request.post('http://127.0.0.1:8076/api/v1/admin/hardware/', {
    data: { revision: snapshot.revision, process: 'Device', key: 'SKYROOF_CAT_PORT', value: '4535' }
  });
  expect(change.ok()).toBeTruthy();
  await panel.getByLabel('Hardware value').fill('4536');
  await panel.getByRole('button', { name: 'SAVE HARDWARE VALUE' }).click();
  await expect(panel.getByText(/Configuration changed on disk/)).toBeVisible();

  await page.getByLabel('Other station URL').fill('http://127.0.0.1:8077');
  await page.getByRole('button', { name: 'ADD WORKSPACE' }).click();
  const remote = page.frameLocator('iframe[title="Station http://127.0.0.1:8077"]');
  await remote.getByLabel('USER').fill('remote-admin');
  await remote.getByLabel('PASSWORD').fill('RemoteBrowserSmokeP@ssw0rd!');
  await remote.getByRole('button', { name: 'SIGN IN' }).click();
  await remote.getByLabel('Open workspace panel').selectOption('hardware');
  const remotePanel = remote.locator('section.panel').filter({ hasText: 'Persistent hardware configuration' });
  await remotePanel.getByRole('button', { name: 'LOAD HARDWARE CONFIG' }).click();
  await expect(remotePanel.getByText('Saved configuration loaded.')).toBeVisible();
  await remotePanel.getByLabel('Hardware field').selectOption({ label: 'Device · SKYROOF_CAT_PORT' });
  await expect(remotePanel.getByLabel('Hardware value')).toHaveValue('4532');
});
