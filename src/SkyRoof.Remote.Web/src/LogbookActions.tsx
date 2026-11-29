import { useState, type FormEvent } from 'react';
import { stationApi } from './stationApi';

type Record = { id: string; call: string; utcMilliseconds: string; mode?: string; band?: string; sent?: string; received?: string };
type Search = { records?: Record[]; nextBeforeId?: string };
type Export = { content?: string; count?: number; nextBeforeId?: string };

export function LogbookActions() {
  const [call, setCall] = useState('');
  const [records, setRecords] = useState<Record[]>([]);
  const [cursor, setCursor] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');
  const [id, setId] = useState(() => crypto.randomUUID());
  async function run(action: () => Promise<void>) {
    setBusy(true); setStatus('');
    try { await action(); } catch (e) { setStatus(String(e)); } finally { setBusy(false); }
  }
  async function search(next: boolean) {
    const page = await stationApi<Search>('logbook/search', { call, beforeId: next ? cursor : '', limit: 100 });
    setRecords(page.records ?? []); setCursor(page.nextBeforeId ?? '');
  }
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const values = Object.fromEntries(new FormData(e.currentTarget));
    await run(async () => {
      await stationApi('logbook/save', { ...values, id, utcMilliseconds: String(Date.now()), txHz: String(Math.round(Number(values.txHz) * 1e6)), rxHz: String(Math.round(Number(values.rxHz) * 1e6)) });
      setId(crypto.randomUUID()); setStatus('QSO saved to Station'); await search(false);
    });
  }
  async function exportPage() {
    const page = await stationApi<Export>('logbook/export', { call, limit: 1000, beforeId: '' });
    const url = URL.createObjectURL(new Blob([page.content ?? ''], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a'); a.href = url; a.download = 'skyroof-logbook.adi'; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    setStatus('Exported ' + (page.count ?? 0) + ' QSOs' + (page.nextBeforeId ? ' · more records exist; export limited to first page' : ''));
  }
  return <section>
    <h4>QSO SEARCH / ENTRY</h4>
    <label>CALL <input value={call} onChange={e => setCall(e.target.value.toUpperCase())}/></label>
    <button disabled={busy} onClick={() => void run(() => search(false))}>SEARCH</button>
    <button disabled={busy || !cursor} onClick={() => void run(() => search(true))}>NEXT PAGE</button>
    <button disabled={busy} onClick={() => void run(exportPage)}>EXPORT ADIF</button>
    <table><thead><tr><th>UTC</th><th>Call</th><th>Mode</th><th>Band</th></tr></thead><tbody>{records.map(r => <tr key={r.id}><td>{new Date(Number(r.utcMilliseconds)).toISOString()}</td><td>{r.call}</td><td>{r.mode}</td><td>{r.band}</td></tr>)}</tbody></table>
    <details><summary>NEW QSO · current UTC on save</summary><form onSubmit={e => void save(e)}>
      {['stationCall','myGrid','call','grid','mode','submode','band','satellite','propagation','sent','received','notes'].map(key => <label key={key}>{key}<input name={key} required={['stationCall','call','mode','band'].includes(key)}/></label>)}
      <label>TX MHz <input name="txHz" type="number" step="any" min="0" defaultValue="0"/></label>
      <label>RX MHz <input name="rxHz" type="number" step="any" min="0" defaultValue="0"/></label>
      <button disabled={busy}>SAVE QSO</button>
    </form></details>
    <p role="status">{status}</p>
  </section>;
}
