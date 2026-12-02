import { expect, test } from '@playwright/test';

test('detached FT4 job can be started, recovered after reload and explicitly stopped', async ({ page }) => {
  const id = '0123456789abcdef0123456789abcdef';
  const token = 'srt_browser_fixture_only';
  let running = false;
  const job = () => ({ jobId: id, mode: 'FT4', state: running ? 'queued' : 'cancelled', running, lastSequence: running ? 1 : 2 });
  await page.route(/\/api\/v1\/station\/auto-jobs(?:\/|\?|$)/, async route => {
    const req = route.request();
    const path = new URL(req.url()).pathname;
    if (path.endsWith('/auto-jobs') && req.method() === 'POST') {
      expect(req.headers().authorization).toBe('Bearer ' + token);
      expect(req.postDataJSON()).toMatchObject({ mode: 'FT4', call: 'K1ABC', grid: 'FN42', frequencyHz: 435550000 });
      running = true;
      return route.fulfill({ json: job() });
    }
    if (path.endsWith('/active')) return route.fulfill({ json: { job: running ? job() : null } });
    if (path.endsWith('/stop')) { running = false; return route.fulfill({ json: job() }); }
    if (path.endsWith('/events')) return route.fulfill({ json: {
      status: job(), events: [
        { sequence: 1, state: 'queued', json: JSON.stringify({ state: 'queued' }) },
        ...(!running ? [{ sequence: 2, state: 'cancelled', json: JSON.stringify({ state: 'cancelled' }) }] : [])
      ].filter(item => item.sequence > Number(new URL(req.url()).searchParams.get('after') ?? 0))
    } });
    return route.abort();
  });
  await page.goto('http://127.0.0.1:8076');
  await page.getByLabel('USER').fill('browser-admin');
  await page.getByLabel('PASSWORD').fill('BrowserSmokeTestP@ssw0rd!');
  await page.getByRole('button', { name: 'SIGN IN' }).click();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  const ft4tx = page.locator('form').filter({ has: page.getByRole('button', { name: 'SEND ONE FT4 SLOT' }) });
  await ft4tx.getByLabel('TX MHz').fill('435.55');
  const ft4 = page.locator('form').filter({ hasText: 'FT4 AUTO QSO' });
  await ft4.getByLabel('MY CALL').fill('K1ABC');
  await ft4.getByLabel('MY GRID').fill('FN42');
  await ft4.getByRole('button', { name: 'DETACHED OPTIONS' }).click();
  await ft4.getByLabel('Station access token').fill(token);
  await ft4.getByRole('button', { name: 'START DETACHED JOB' }).click();
  await expect(ft4.getByText('Station job ' + id, { exact: false })).toBeVisible();
  await expect(ft4.getByLabel('Station access token')).toHaveValue('');
  await page.reload();
  await expect(page.getByText('SignalR/MessagePack connected')).toBeVisible();
  const jobs = page.getByRole('region', { name: 'Station detached jobs' });
  await jobs.getByRole('button', { name: 'FIND ACTIVE JOB' }).click();
  await expect(jobs.getByLabel('Station job ID')).toHaveValue(id);
  await expect(jobs.getByText('FT4 · queued · ' + id)).toBeVisible();
  await jobs.getByRole('button', { name: 'STOP STATION JOB' }).click();
  await expect(jobs.getByText('FT4 · cancelled · ' + id)).toBeVisible();
  await expect(jobs.getByText('2 · cancelled', { exact: false })).toBeVisible();
  await jobs.getByRole('button', { name: 'FIND ACTIVE JOB' }).click();
  await expect(jobs.getByText('No active detached job for this account.')).toBeVisible();
});
