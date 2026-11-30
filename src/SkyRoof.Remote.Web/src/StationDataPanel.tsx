import { useState } from 'react';
import { LogbookActions } from './LogbookActions';

type Component = { name: string; state: string; pid?: number; failureCount?: number; detail?: string; exitCode?: number };
type Diagnostics = { stationId: string; supervisorState: string; components: Component[] };
type Qso = { id: string; call: string; utcMilliseconds: string; mode: string; submode?: string; band?: string; sent?: string; received?: string };
type SyncPage = { databaseId: string; nextRevision: string; hasMore?: boolean; entries?: { revision: string; record: Qso; deleted?: boolean }[] };

async function get<T>(path: string): Promise<T> {
  const response = await fetch(path, { credentials: 'include', cache: 'no-store' });
  if (!response.ok) throw new Error('Station API HTTP ' + response.status);
  return await response.json() as T;
}

export function StationDataPanel() {
  const [diagnostics, setDiagnostics] = useState<Diagnostics | null>(null);
  const [rows, setRows] = useState<Qso[]>([]);
  const [database, setDatabase] = useState('');
  const [revision, setRevision] = useState('0');
  const [hasMore, setHasMore] = useState(false);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('Ready');

  async function run(action: () => Promise<void>) {
    setBusy(true);
    try { await action(); }
    catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  async function sync(reset: boolean) {
    const params = new URLSearchParams({ afterRevision: reset ? '0' : revision, databaseId: reset ? '' : database, limit: '100' });
    const page = await get<SyncPage>('/api/v1/station/logbook/sync?' + params);
    setRows(previous => {
      const next = new Map((reset ? [] : previous).map(row => [row.id, row]));
      for (const entry of page.entries ?? []) {
        if (entry.deleted) next.delete(entry.record.id);
        else next.set(entry.record.id, entry.record);
      }
      return [...next.values()];
    });
    setDatabase(page.databaseId);
    setRevision(page.nextRevision ?? '0');
    setHasMore(Boolean(page.hasMore));
    setStatus('Logbook synchronized through revision ' + (page.nextRevision ?? '0'));
  }

  return <section className="panel">
    <header>Station diagnostics / logbook</header>
    <button disabled={busy} onClick={() => void run(async () => {
      setDiagnostics(await get<Diagnostics>('/api/v1/station/diagnostics'));
      setStatus('Diagnostics refreshed');
    })}>REFRESH DIAGNOSTICS</button>
    {diagnostics && <>
      <p>{diagnostics.stationId} · Supervisor: {diagnostics.supervisorState}</p>
      <table><thead><tr><th>Component</th><th>State</th><th>PID</th><th>Failures</th><th>Detail</th></tr></thead>
        <tbody>{diagnostics.components.map((item, i) => <tr key={i}>
          <td>{item.name}</td><td>{item.state}</td><td>{item.pid ?? '—'}</td><td>{item.failureCount ?? 0}</td>
          <td>{item.detail ?? ''}{item.exitCode === undefined ? '' : ' exit ' + item.exitCode}</td>
        </tr>)}</tbody></table>
    </>}
    <p><button disabled={busy} onClick={() => void run(() => sync(true))}>LOAD LOGBOOK</button>{' '}
      <button disabled={busy || !database} onClick={() => void run(() => sync(false))}>{hasMore ? 'NEXT PAGE' : 'SYNC QSO CHANGES'}</button></p>
    <table><thead><tr><th>UTC</th><th>Call</th><th>Mode</th><th>Band</th><th>RST S/R</th></tr></thead>
      <tbody>{rows.map(row => <tr key={row.id}><td>{new Date(Number(row.utcMilliseconds)).toISOString()}</td>
        <td>{row.call}</td><td>{row.submode || row.mode}</td><td>{row.band}</td><td>{row.sent}/{row.received}</td></tr>)}</tbody></table>
    <LogbookActions />
    <p role="status">{status}</p>
  </section>;
}
