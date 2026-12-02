import { useState } from 'react';
import { stationApi } from './stationApi';

type Props = {
  busy: boolean; onRefresh: () => Promise<void>; onRun: (action: () => Promise<void>) => Promise<void>;
  onStatus: (status: string) => void;
};

export function LogbookTransfer({ busy, onRefresh, onRun, onStatus }: Props) {
  const [file, setFile] = useState<File | null>(null);
  const [fallback, setFallback] = useState('');
  async function importAdif() {
    if (!file) return;
    const result = await stationApi<{ count?: number }>('logbook/import', {
      content: await file.text(), fallbackStationCall: fallback
    });
    await onRefresh();
    onStatus('Imported / confirmed ' + (result.count ?? 0) + ' QSOs');
  }
  async function sync(provider: 'wavelog' | 'qrz') {
    const result = await stationApi<{ pulled?: number; matched?: number; pushed?: number; skipped?: number; hasMore?: boolean; profiles?: { profileId: number; stationCall: string; grid?: string; hasMore?: boolean }[] }>('logbook/external-sync', { provider });
    await onRefresh();
    onStatus(provider.toUpperCase() + ': ' + (result.pulled ?? 0) + ' pulled, ' + (result.matched ?? 0) +
      ' matched, ' + (result.pushed ?? 0) + ' pushed, ' + (result.skipped ?? 0) + ' skipped. ' +
      (result.hasMore ? 'More pending; sync again.' : 'Up to date.') + ' Profiles: ' +
      (result.profiles ?? []).map(p => p.profileId + ' ' + p.stationCall + ' ' + (p.grid ?? '')).join(', '));
  }
  return <section>
    <h4>ADIF / EXTERNAL SYNC</h4>
    <label>ADIF file <input type="file" accept=".adi,.adif" onChange={e => setFile(e.target.files?.[0] ?? null)} /></label>
    <label>Fallback station call <input value={fallback} onChange={e => setFallback(e.target.value.toUpperCase())} /></label>
    <button disabled={busy || !file} onClick={() => void onRun(importAdif)}>IMPORT ADIF</button>
    <button disabled={busy} onClick={() => void onRun(() => sync('wavelog'))}>SYNC WAVELOG</button>
    <button disabled={busy} onClick={() => void onRun(() => sync('qrz'))}>SYNC QRZ</button>
    <small>Uses Station configuration. Incremental additions only; use reconciliation for existing contacts and deletions.</small>
  </section>;
}
