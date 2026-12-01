import { useState } from 'react';
import { stationApi } from './stationApi';
import { WavelogBatchPanel } from './WavelogBatchPanel';

type Result = { remoteId?: string; state: string; detail?: string; localDeleted?: boolean; remoteMissing?: boolean;
  differences?: { field: string; localValue?: string; remoteValue?: string; conflict?: boolean }[] };
type Props = { selectedId: string; busy: boolean; onRun: (action: () => Promise<void>) => Promise<void>; onRefresh: () => Promise<void> };

export function WavelogReconcilePanel({ selectedId, busy, onRun, onRefresh }: Props) {
  const [localId, setLocalId] = useState(selectedId);
  const [remoteId, setRemoteId] = useState('');
  const [profile, setProfile] = useState('1');
  const [result, setResult] = useState<Result | null>(null);
  async function reconcile(resolution: string) {
    setResult(null);
    const reply = await stationApi<Result>('logbook/reconcile', {
      profileId: Number(profile), localId: localId.trim(), remoteId: remoteId.trim() || '0', resolution
    });
    setResult(reply);
    if (reply.remoteId) setRemoteId(String(reply.remoteId));
    if (resolution !== 'preview') await onRefresh();
  }
  return <details open={selectedId ? true : undefined}>
    <summary>WAVELOG RECONCILIATION</summary>
    <label>Profile ID <input type="number" min="1" value={profile} onChange={e => setProfile(e.target.value)} /></label>
    <label>Station QSO ID <input value={localId} onChange={e => setLocalId(e.target.value)} /></label>
    <label>Remote ID (optional) <input value={remoteId} onChange={e => setRemoteId(e.target.value)} /></label>
    {(['preview', 'merge', 'local', 'remote'] as const).map((resolution, i) =>
      <button key={resolution} disabled={busy || !localId.trim()} onClick={() => void onRun(() => reconcile(resolution))}>
        {['PREVIEW', 'MERGE NON-CONFLICTING', 'PREFER STATION', 'PREFER WAVELOG'][i]}</button>)}
    <WavelogBatchPanel profile={Number(profile)} busy={busy} onRun={onRun} onRefresh={onRefresh} />
    <small>Preview does not write. Prefer actions explicitly choose a side; deletion may affect either log. Keep the Station ID to reconcile deleted records.</small>
    {result && <div role="status"><p>{result.state} · {result.detail}</p>
      <table><thead><tr><th>Field</th><th>Station</th><th>Wavelog</th><th>Conflict</th></tr></thead>
        <tbody>{result.differences?.map(d => <tr key={d.field}><td>{d.field}</td><td>{d.localValue}</td><td>{d.remoteValue}</td><td>{d.conflict ? 'YES' : '—'}</td></tr>)}</tbody>
      </table></div>}
  </details>;
}
