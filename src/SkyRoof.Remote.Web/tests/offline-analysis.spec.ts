import { expect, test } from '@playwright/test';

function stereoWav(frames: number) {
  const wav = Buffer.alloc(44 + frames * 4);
  wav.write('RIFF', 0);
  wav.writeUInt32LE(wav.length - 8, 4);
  wav.write('WAVEfmt ', 8);
  wav.writeUInt32LE(16, 16);
  wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(2, 22);
  wav.writeUInt32LE(48000, 24);
  wav.writeUInt32LE(192000, 28);
  wav.writeUInt16LE(4, 32);
  wav.writeUInt16LE(16, 34);
  wav.write('data', 36);
  wav.writeUInt32LE(frames * 4, 40);
  wav.writeInt16LE(100, 44);
  wav.writeInt16LE(-1234, 46);
  return wav;
}

test('offline FT4 upload extracts the requested PCM channel', async ({ page }) => {
  let received = false;
  await page.route('**/api/v1/dsp/offline/slot?mode=FT4', async route => {
    const body = route.request().postDataBuffer();
    expect(body?.length).toBe(290304 * 2);
    expect(body?.readInt16LE(0)).toBe(-1234);
    received = true;
    await route.fulfill({ json: { messages: ['CQ K1ABC FN42'] } });
  });
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  await page.getByText('OFFLINE DIGITAL WAV ANALYSIS', { exact: true }).click();
  await page.getByLabel('AF WAV').setInputFiles({
    name: 'fixture.wav', mimeType: 'audio/wav', buffer: stereoWav(290304)
  });
  await page.getByLabel('Right AF').check();
  await page.getByRole('button', { name: 'DECODE AF SLOT', exact: true }).click();
  await expect(page.getByText('CQ K1ABC FN42', { exact: true })).toBeVisible();
  expect(received).toBe(true);
});
