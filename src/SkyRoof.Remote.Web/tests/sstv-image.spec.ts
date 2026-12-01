import { expect, test } from '@playwright/test';

test('SSTV waits for the current picture and encodes without requesting TX', async ({ page }) => {
  let encoded = false;
  let transmitted = false;
  await page.route('**/api/v1/dsp/sstv/modes', route => route.fulfill({
    json: [{ name: 'Robot 36', width: 320, height: 240 }]
  }));
  await page.route('**/api/v1/dsp/sstv/transmit', route => {
    transmitted = true;
    return route.abort();
  });
  await page.route('**/api/v1/dsp/sstv/encode?*', async route => {
    const request = route.request();
    const query = new URL(request.url()).searchParams;
    expect(query.get('mode')).toBe('Robot 36');
    expect(query.get('callsign')).toBe('K1ABC');
    expect(query.get('cw')).toBe('true');
    const png = request.postDataBuffer();
    expect(png?.readUInt32BE(16)).toBe(320);
    expect(png?.readUInt32BE(20)).toBe(240);
    encoded = true;
    await route.fulfill({ contentType: 'audio/wav', body: Buffer.alloc(44) });
  });
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  await page.getByLabel('Open workspace panel').selectOption('sstv');
  await page.getByRole('button', { name: 'LOAD SSTV MODES' }).click();
  await expect(page.getByText('1 native SSTV encoder modes')).toBeVisible();
  const encode = page.getByRole('button', { name: 'ENCODE PICTURE' });
  const picker = page.getByLabel('Source picture');
  await picker.setInputFiles({ name: 'bad.png', mimeType: 'image/png', buffer: Buffer.from('invalid') });
  await expect(page.getByText('Unable to decode source picture.')).toBeVisible();
  await expect(encode).toBeDisabled();
  const data = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 2; canvas.height = 2;
    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error('Canvas unavailable');
    ctx.fillStyle = '#c02040'; ctx.fillRect(0, 0, 2, 2);
    return canvas.toDataURL('image/png').split(',')[1];
  });
  await picker.setInputFiles({ name: 'picture.png', mimeType: 'image/png', buffer: Buffer.from(data, 'base64') });
  await expect(encode).toBeEnabled();
  await page.getByLabel('ID callsign').fill('K1ABC');
  await page.getByLabel('CW ID', { exact: true }).check();
  await encode.click();
  await expect(page.getByText('Selected TX waveform: sstv-Robot 36.wav')).toBeVisible();
  expect(encoded).toBe(true);
  expect(transmitted).toBe(false);
});
