import { expect, test } from '@playwright/test';

test('SSTV waits for the current picture and encodes without requesting TX', async ({ page }) => {
  let encoded = false;
  let transmitted = false;
  await page.route('**/api/v1/dsp/sstv/modes', route => route.fulfill({
    json: [{ name: 'Robot 36', width: 320, height: 240 }]
  }));
  await page.route(/\/api\/v1\/dsp\/sstv\/transmit(?:\?.*)?$/, route => {
    transmitted = true;
    return route.abort();
  });
  await page.route('**/api/v1/dsp/sstv/encode?*', async route => {
    const request = route.request();
    const query = new URL(request.url()).searchParams;
    expect(query.get('mode')).toBe('Robot 36');
    expect(query.get('callsign')).toBe('K1ABC');
    expect(query.get('cw')).toBe('true');
    expect(query.get('clockPpm')).toBe('100');
    expect(query.get('level')).toBe('0.75');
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
  await page.getByText('SSTV PICTURES AND TEMPLATES', { exact: true }).click();
  await page.getByLabel('Library name').fill('Fixture picture');
  await page.getByRole('button', { name: 'SAVE PICTURE', exact: true }).click();
  const library = page.getByRole('combobox', { name: 'Local library entry', exact: true });
  await expect(library.locator('option').filter({ hasText: 'picture: Fixture picture' })).toHaveCount(1);
  await page.getByLabel('Caption', { exact: true }).fill('CQ SSTV');
  await page.getByLabel('Library name').fill('Fixture template');
  await page.getByRole('button', { name: 'SAVE TEMPLATE', exact: true }).click();
  await expect(library.locator('option').filter({ hasText: 'template: Fixture template' })).toHaveCount(1);
  await page.getByLabel('ID callsign').fill('CHANGED');
  await page.getByLabel('Caption', { exact: true }).fill('changed');
  await page.getByLabel('CW ID', { exact: true }).uncheck();
  await library.selectOption({ label: 'template: Fixture template' });
  await page.getByRole('button', { name: 'LOAD ENTRY', exact: true }).click();
  await expect(page.getByLabel('ID callsign')).toHaveValue('K1ABC');
  await expect(page.getByLabel('Caption', { exact: true })).toHaveValue('CQ SSTV');
  await expect(page.getByLabel('CW ID', { exact: true })).toBeChecked();
  await picker.setInputFiles([]);
  await expect(encode).toBeDisabled();
  await library.selectOption({ label: 'picture: Fixture picture' });
  await page.getByRole('button', { name: 'LOAD ENTRY', exact: true }).click();
  await expect(encode).toBeEnabled();
  const exchange = {
    schema: 1, name: 'Desktop exchange fixture',
    template: { modeName: 'Robot 36', call: 'K1ABC', cw: true, fsk: false,
      style: 'QSL 卡片', layers: Array.from({ length: 8 }, (_, i) => ({
        text: i === 0 ? 'Portable CQ' : '', x: 4, y: 4 + i * 11, size: 6, color: '#ffffff'
      })) },
    picture: { name: 'portable.png', mime: 'image/png', data }
  };
  await page.getByLabel('Import SSTV exchange').setInputFiles({
    name: 'desktop.sstv.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(exchange))
  });
  await expect(page.getByText('Imported into editor. Save to library if desired.')).toBeVisible();
  await expect(page.getByLabel('Caption', { exact: true })).toHaveValue('Portable CQ');
  await expect(page.getByLabel('ID callsign')).toHaveValue('K1ABC');
  await expect(page.getByLabel('Picture style')).toHaveValue('QSL 卡片');
  await expect(encode).toBeEnabled();
  expect(encoded).toBe(false);
  expect(transmitted).toBe(false);
  await page.getByLabel('TX clock ppm').fill('100');
  await page.getByLabel('TX level %').fill('75');
  await encode.click();
  await expect(page.getByText('Selected TX waveform: sstv-Robot 36.wav')).toBeVisible();
  expect(encoded).toBe(true);
  expect(transmitted).toBe(false);
  // Query through a fresh database connection after the UI writes committed.
  const stored = await page.evaluate(() => new Promise<string[]>((resolve, reject) => {
    const request = indexedDB.open('skyroof-sstv-library', 1);
    request.onerror = () => reject(request.error);
    request.onsuccess = () => {
      const db = request.result;
      const tx = db.transaction('entries', 'readonly');
      const read = tx.objectStore('entries').getAll();
      tx.oncomplete = () => { resolve(read.result.map(item => item.name)); db.close(); };
      tx.onabort = () => { reject(tx.error); db.close(); };
    };
  }));
  expect(stored.sort()).toEqual(['Fixture picture', 'Fixture template']);
  await page.getByRole('button', { name: 'DELETE ENTRY', exact: true }).click();
  await expect(library.locator('option').filter({ hasText: 'picture: Fixture picture' })).toHaveCount(0);
});
