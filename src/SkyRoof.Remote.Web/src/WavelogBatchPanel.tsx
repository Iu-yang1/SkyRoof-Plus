import { useState } from 'react';
import { stationApi } from './stationApi';

type Batch = { hasMore?: boolean; entries?: { localId: string; error?: string; reconciliation?: { state: string; detail?: string } }[] };
type Props = { profile: number; busy: boolean; onRun: (action: () => Promise<void>) => Promise<void>; onRefresh: () => Promise<void> };

export function WavelogBatchPanel({ profile, busy, onRun, onRefresh }: Props) {
  const [result, setResult] = useState<Batch | null>(null);
  async function run(preview: boolean) {
    setResult(await stationApi<Batch>('logbook/reconcile-batch', { profileId: profile, limit: 10, preview }));
    if (!preview) await onRefresh();
  }
  return <section aria-label="Wavelog history batch">
    <button disabled={busy} onClick={() => void onRun(() => run(true))}>PREVIEW HISTORY PAGE</button>
    <button disabled={busy} onClick={() => void onRun(() => run(false))}>MERGE HISTORY PAGE</button>
    {result && <><p>{result.hasMore ? 'More pending' : 'History cycle complete'}</p>
      <table><thead><tr><th>Local QSO ID</th><th>Result</th></tr></thead>
        <tbody>{result.entries?.map(e => <tr key={e.localId}><td>{e.localId}</td><td>{e.error || e.reconciliation?.state} {e.reconciliation?.detail}</td></tr>)}</tbody></table></>}
    <small>Only delivered QSOs; independent durable page cursors. Conflicts, tombstones and missing remote records remain available for individual review.</small>
  </section>;
}
