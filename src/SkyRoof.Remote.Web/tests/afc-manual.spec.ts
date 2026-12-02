import { expect, test } from '@playwright/test';

test('AFC uses explicit manual target and center only on operator request', async ({ page }) => {
  let starts = 0;
  let retargets = 0;
  const afc = { running: false, spectrum: { relativeDb: [0, 10, 50, 10, 0] } };
  await page.route('**/api/v1/station/tracking/status', route => route.fulfill({
    json: { running: true, jobId: 'manual-afc-fixture' }
  }));
  await page.route('**/api/v1/station/afc/status', route => route.fulfill({ json: afc }));
  await page.route('**/api/v1/station/afc/start', route => {
    const request = route.request().postDataJSON();
    expect(request.target.targetHz).toBe(1250);
    expect(request.target.centerHz).toBe(1250);
    expect(request.control.centerHz).toBe(1250);
    expect(request.control.gentleRelease).toBe(false);
    expect(request.control.jobId).toBe('manual-afc-fixture');
    starts++;
    afc.running = true;
    return route.fulfill({ json: afc });
  });
  await page.route('**/api/v1/station/afc/retarget', route => {
    const request = route.request().postDataJSON();
    expect(request.targetHz).toBe(-800);
    expect(request).not.toHaveProperty('centerHz');
    retargets++;
    return route.fulfill({ json: afc });
  });
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  await page.getByLabel('Open workspace panel').selectOption('afc');
  const target = page.getByLabel('TARGET Hz', { exact: true });
  await target.fill('1250');
  await page.getByRole('button', { name: 'CENTER ON TARGET' }).click();
  await expect(page.getByLabel('CENTER Hz', { exact: true })).toHaveValue('1250');
  await page.getByLabel('Gentle release').uncheck();
  expect(starts).toBe(0);
  await page.getByRole('button', { name: 'START AFC' }).click();
  const retarget = page.getByRole('button', { name: 'RETARGET', exact: true });
  await expect(retarget).toBeEnabled();
  expect(starts).toBe(1);
  const spectrum = page.getByRole('img', { name: 'Station AFC relative IF spectrum' });
  await spectrum.evaluate(svg => {
    const element = svg as unknown as SVGSVGElement;
    const matrix = element.getScreenCTM();
    if (!matrix) throw new Error('Missing spectrum transform');
    const point = new DOMPoint(208, 40).matrixTransform(matrix);
    element.dispatchEvent(new MouseEvent('click', { bubbles: true, clientX: point.x, clientY: point.y }));
  });
  // MouseEvent rounds physical screen coordinates; allow a few Hz at UI scale.
  await expect.poll(async () => Math.abs(Number(await target.inputValue()) + 800)).toBeLessThan(60);
  await target.fill('-800');
  await page.getByLabel('Explicit center').uncheck();
  expect(retargets).toBe(0);
  await target.fill('');
  await expect(retarget).toBeDisabled();
  await target.fill('-800');
  await retarget.click();
  await expect.poll(() => retargets).toBe(1);
});
