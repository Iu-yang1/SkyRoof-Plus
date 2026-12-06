import { expect, test } from '@playwright/test';

test('authenticated SkyRoof Remote Dockview workstation renders and saves layout', async ({ page }) => {
  await page.route('**/api/v1/media/rx-status', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({
      epoch: 147, source: 'icom-lan', streamActive: true, state: 'publishing',
      framesWritten: 22, samplesSkipped: 480, datagramsReceived: 26,
      datagramsOutOfOrder: 2, datagramsDropped: 1, datagramsMissing: 1
    })
  }));
  await page.goto('http://127.0.0.1:8076');
  await expect(page.getByRole('heading', { name: 'SkyRoof Remote' })).toBeVisible();
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();

  const localSlot = page.locator('.workspace-slot').first();
  await expect(page.getByText('REMOTE V1 · DEV PROTOTYPE')).toBeVisible();
  // An omitted EL must not silently become 0° and steer a real rotator.
  const rotatorPanel = localSlot.locator('.rotator-panel');
  await rotatorPanel.getByLabel('Park waypoints').fill('90,');
  await rotatorPanel.getByRole('button', { name: 'PARK ROUTE' }).click();
  await expect(rotatorPanel.getByText(
    'PARK failed or interrupted: Error: Park route must contain AZ,EL pairs separated by semicolons.'
  )).toBeVisible();
  await expect(localSlot.getByText('RADIO · LIVE CAT READBACK')).toBeVisible();
  const parameters = localSlot.locator('.radio-panel .radio-parameters');
  await parameters.locator('summary').click();
  await parameters.getByLabel('Radio parameter').selectOption('SPAN');
  await parameters.getByLabel('Receiver').selectOption('SUB');
  await parameters.getByLabel('Parameter value').selectOption('50000');
  await expect(parameters.getByRole('button', { name: 'APPLY PARAMETER' })).toBeEnabled();
  await parameters.getByLabel('Radio parameter').selectOption('FIXED_EDGE');
  await expect(parameters.getByLabel('Band range')).toBeVisible();
  await expect(parameters.getByRole('button', { name: 'APPLY PARAMETER' })).toBeDisabled();
  await parameters.locator('summary').click();
  await expect(localSlot.getByText('48,000 samples/s · PCM16 · SAP/1')).toBeVisible();
  await expect(localSlot.getByText('MEDIA · RX ACTIVE · icom-lan · Epoch 147')).toBeVisible();
  await expect(localSlot.getByText(/Source frames 22.*Missing samples 480/)).toBeVisible();
  await expect(localSlot.getByText('FT4 / Q65 / CW CONSOLE')).toBeVisible();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();

  await page.getByRole('button', { name: 'SAVE LAYOUT' }).click();
  const stored = await page.evaluate(() => localStorage.getItem('skyroof.layout.local'));
  expect(stored).toBeTruthy();

  const originalLocal = await localSlot.elementHandle();
  expect(originalLocal).toBeTruthy();
  await expect(localSlot).toBeVisible();
  await page.getByLabel('Other station URL').fill('http://127.0.0.1:8077');
  await page.getByRole('button', { name: 'ADD WORKSPACE' }).click();
  const remoteSlot = page.locator('.workspace-slot').nth(1);
  const remote = page.frameLocator('iframe[title="Station http://127.0.0.1:8077"]');
  await expect(localSlot).toBeHidden();
  await expect(remoteSlot).toBeVisible();
  await expect(remote.getByRole('heading', { name: 'SkyRoof Remote' })).toBeVisible();
  await remote.getByLabel('USER').fill('remote-admin');
  await remote.getByLabel('PASSWORD').fill('RemoteBrowserSmokeP@ssw0rd!');
  await remote.getByRole('button', { name: 'SIGN IN' }).click();
  await expect(remote.getByText(/beta · remote-admin · SignalR\/MessagePack connected/)).toBeVisible();
  await expect(remote.getByText('RADIO · LIVE CAT READBACK')).toBeVisible();
  await expect(remote.getByRole('button', { name: 'PLAY RX' })).toBeEnabled();
  const originalRemote = await remoteSlot.locator('iframe').elementHandle();
  expect(originalRemote).toBeTruthy();
  expect(await originalLocal!.evaluate(node => node.isConnected)).toBe(true);

  await page.getByRole('button', { name: 'Local Station' }).click();
  await expect(localSlot).toBeVisible();
  await expect(remoteSlot).toBeHidden();
  expect(await originalLocal!.evaluate(node => node.isConnected)).toBe(true);
  expect(await originalRemote!.evaluate(node => node.isConnected)).toBe(true);
  await expect(localSlot.getByText('RADIO · LIVE CAT READBACK')).toBeVisible();
  await expect(remote.locator('button').filter({ hasText: /^PLAY RX$/ })).toBeDisabled();

  await page.getByRole('button', { name: 'http://127.0.0.1:8077', exact: true }).click();
  await expect(remote.getByText(/beta · remote-admin · SignalR\/MessagePack connected/)).toBeVisible();
  await expect(remote.getByRole('button', { name: 'PLAY RX' })).toBeEnabled();
  await page.getByRole('button', { name: 'Close http://127.0.0.1:8077' }).click();
  await expect(localSlot).toBeVisible();
  await expect(page.locator('iframe[title="Station http://127.0.0.1:8077"]')).toHaveCount(0);
});

test('station control recovers when first SignalR negotiation fails', async ({ page }) => {
  let attempts = 0;
  await page.route('**/hub/control/negotiate*', async route => {
    attempts++;
    if (attempts === 1) await route.abort('failed');
    else await route.continue();
  });

  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();

  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible({ timeout: 20000 });
  expect(attempts).toBeGreaterThanOrEqual(2);
});

test('English and Chinese switch without reconnecting or changing saved layout keys', async ({ page }) => {
  await page.goto('http://127.0.0.1:8076');
  const picker = page.getByLabel('Language / 语言');
  await picker.selectOption('zh-CN');
  await expect(page.getByText('台站登录')).toBeVisible();
  await page.getByLabel('用户名').fill('browser-admin');
  await page.getByLabel('密码').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: '登录', exact: true }).click();
  await expect(page.getByText('电台 · CAT 实时读回')).toBeVisible();
  await expect(page.getByText('SignalR/MessagePack 已连接')).toBeVisible();
  const slot = page.locator('.workspace-slot').first();
  const original = await slot.elementHandle();
  await page.getByRole('button', { name: '保存布局' }).click();
  const layout = await page.evaluate(() => localStorage.getItem('skyroof.layout.local'));
  await picker.selectOption('en');
  await expect(page.getByText('RADIO · LIVE CAT READBACK')).toBeVisible();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  expect(await original!.evaluate(node => node.isConnected)).toBe(true);
  expect(await page.evaluate(() => localStorage.getItem('skyroof.layout.local'))).toBe(layout);
  await picker.selectOption('zh-CN');
  await page.reload();
  await expect(page.getByText('电台 · CAT 实时读回')).toBeVisible();
  await expect(page.locator('html')).toHaveAttribute('lang', 'zh-CN');
});

test('CW QSO review retries identical Station record and survives New QSO without sending RF', async ({ page }) => {
  const attempts: unknown[] = [];
  let transmissions = 0;
  await page.route('**/api/v1/device/cw/send', async route => {
    transmissions++;
    await route.abort();
  });
  await page.route('**/api/v1/station/logbook/save', async route => {
    const payload = route.request().postDataJSON();
    attempts.push(payload);
    if (attempts.length === 1) await route.fulfill({ status:503, contentType:'application/json', body:JSON.stringify({detail:'Simulated lost acknowledgement'}) });
    else await route.fulfill({ status:200, contentType:'application/json', body:JSON.stringify(payload) });
  });
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name:'SIGN IN' }).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible({ timeout:20000 });
  const cw = page.locator('.workspace-slot').first().locator('.cw-workbench');
  const fields = cw.locator('.cw-qso-fields');
  await fields.getByLabel('CALL', { exact:true }).fill('K1ABC');
  await fields.getByLabel('MY CALL', { exact:true }).fill('BG5JSU');
  await fields.getByLabel('RST RX', { exact:true }).fill('579');
  await fields.getByRole('button', { name:'LOG…', exact:true }).click();
  const review = cw.getByRole('region', { name:'CW QSO log review' });
  await expect(review.getByLabel('CALL', { exact:true })).toHaveValue('K1ABC');
  await review.getByLabel('BAND', { exact:true }).fill('2m');
  await review.getByLabel('SATELLITE', { exact:true }).fill('RS-44');
  await review.getByLabel('UTC', { exact:true }).fill('2026-12-06T04:00:00');
  await expect.poll(() => attempts.length).toBe(0);
  await review.getByRole('button', { name:'SAVE QSO', exact:true }).click();
  await expect(review.getByRole('status')).toContainText('Simulated lost acknowledgement');
  await fields.getByRole('button', { name:'NEW QSO', exact:true }).click();
  await expect(fields.getByLabel('CALL', { exact:true })).toHaveValue('');
  await expect(review.getByLabel('CALL', { exact:true })).toHaveValue('K1ABC');
  await page.reload();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible({ timeout:20000 });
  await expect(review.getByLabel('CALL', {exact:true})).toHaveValue('K1ABC');
  await review.getByRole('button', { name:'RETRY SAME QSO', exact:true }).click();
  await expect(review.getByRole('status')).toContainText('QSO saved to Station');
  expect(attempts).toHaveLength(2);
  expect(attempts[1]).toEqual(attempts[0]);
  expect(attempts[0]).toMatchObject({call:'K1ABC',stationCall:'BG5JSU',mode:'CW',band:'2m',satellite:'RS-44',propagation:'SAT',sent:'599',received:'579'});
  expect(transmissions).toBe(0);
  await review.getByRole('button', {name:'CLOSE',exact:true}).click();
  await expect(review).toHaveCount(0);
});
