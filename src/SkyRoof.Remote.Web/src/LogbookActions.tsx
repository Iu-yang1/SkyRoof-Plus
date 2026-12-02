import { useState, useContext, useRef, type FormEvent } from 'react';
import { DeviceHubContext, type DeviceReadback } from './host';
import { LogbookTransfer } from './LogbookTransfer';
import { WavelogReconcilePanel } from './WavelogReconcilePanel';
import { LogbookEditor, type QsoRecordDto } from './LogbookEditor';
import { stationApi } from './stationApi';

type Record = QsoRecordDto;
type Search = { records?: Record[]; nextBeforeId?: string };
type Export = { content?: string; count?: number; nextBeforeId?: string };

function newId() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2, '0')).join('');
}

export function LogbookActions() {
  const hub = useContext(DeviceHubContext);
  const form = useRef<HTMLFormElement>(null);
  const [call, setCall] = useState('');
  const [records, setRecords] = useState<Record[]>([]);
  const [cursor, setCursor] = useState('');
  const [editing, setEditing] = useState<Record | null>(null);
  const [reconcileId, setReconcileId] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');
  const [id, setId] = useState(newId);
  const [utc, setUtc] = useState(() => Date.now());
  async function run(action: () => Promise<void>) {
    setBusy(true); setStatus('');
    try { await action(); } catch (e) { setStatus(String(e)); } finally { setBusy(false); }
  }
  async function search(next: boolean) {
    const page = await stationApi<Search>('logbook/search', { call, beforeId: next ? cursor : '', limit: 100 });
    setRecords(page.records ?? []); setCursor(page.nextBeforeId ?? '');
  }
  function field(name: string) {
    return form.current?.elements.namedItem(name) as HTMLInputElement | null;
  }
  async function fillCat() {
    if (!hub) throw new Error('No Station control connection');
    const radio = await hub.invoke<DeviceReadback>('GetCatReadback');
    const tx = field('txHz'), rx = field('rxHz'), mode = field('mode');
    if (tx) tx.value = String(radio.TxFrequencyHz / 1e6);
    if (rx) rx.value = String(radio.RxFrequencyHz / 1e6);
    if (mode) mode.value = ['USB', 'LSB'].includes(radio.TxMode) ? 'SSB' : radio.TxMode;
    setStatus('CAT frequency and mode loaded; confirm band and satellite.');
  }
  async function lookup() {
    const dx = field('call')?.value.trim().toUpperCase();
    if (!dx) throw new Error('Enter DX callsign');
    const result = await stationApi<Search>('logbook/search', { call: dx, limit: 100 });
    const exact = (result.records ?? []).filter(row => row.call === dx);
    for (const name of ['grid', 'name', 'state'] as const) {
      const input = field(name);
      const prior = exact.find(row => row[name])?.[name];
      if (input && !input.value && prior) input.value = prior;
    }
    setStatus(exact.length ? 'Worked before · ' + exact.length + ' matching recent records' : 'No exact call in returned history');
  }
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const values = Object.fromEntries(new FormData(e.currentTarget));
    await run(async () => {
      await stationApi('logbook/save', { ...values, id, utcMilliseconds: String(utc), txHz: String(Math.round(Number(values.txHz) * 1e6)), rxHz: String(Math.round(Number(values.rxHz) * 1e6)) });
      setId(newId()); setUtc(Date.now()); setStatus('QSO saved to Station'); await search(false);
    });
  }
  async function exportPage() {
    let next = '', count = 0;
    const parts: string[] = [];
    do {
      const page = await stationApi<Export>('logbook/export', { call, limit: 100, beforeId: next });
      const content = page.content ?? '';
      const headerEnd = content.indexOf('<EOH>');
      if (headerEnd < 0) throw new Error('Invalid ADIF page');
      parts.push(parts.length === 0 ? content : content.slice(headerEnd + 5));
      count += page.count ?? 0;
      const cursor = page.nextBeforeId ?? '';
      if (cursor && cursor === next) throw new Error('Logbook cursor did not advance');
      next = cursor;
    } while (next);
    const url = URL.createObjectURL(new Blob(parts, { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a'); a.href = url; a.download = 'skyroof-logbook.adi'; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    setStatus('Exported ' + count + ' QSOs');
  }
  return <section>
    <h4>QSO SEARCH / ENTRY</h4>
    <label>CALL <input value={call} onChange={e => setCall(e.target.value.toUpperCase())}/></label>
    <button disabled={busy} onClick={() => void run(() => search(false))}>SEARCH</button>
    <button disabled={busy || !cursor} onClick={() => void run(() => search(true))}>NEXT PAGE</button>
    <button disabled={busy} onClick={() => void run(exportPage)}>EXPORT ADIF</button>
    <table><thead><tr><th>UTC</th><th>Call</th><th>Mode</th><th>Band</th></tr></thead><tbody>{records.map(r => <tr key={r.id}><td>{new Date(Number(r.utcMilliseconds)).toISOString()}</td><td>{r.call}</td><td>{r.mode}</td><td>{r.band}</td><td><button disabled={busy} onClick={() => setEditing(r)}>EDIT</button> <button disabled={busy} onClick={() => setReconcileId(r.id)}>RECONCILE</button></td></tr>)}</tbody></table>
    <details><summary>NEW QSO</summary><form ref={form} onSubmit={e => void save(e)}>
      <label>UTC <input type="datetime-local" step="1" value={new Date(utc).toISOString().slice(0, 19)} onChange={e => { const ms = Date.parse(e.target.value + 'Z'); if (Number.isFinite(ms)) setUtc(ms); }} required /></label>
      {['stationCall','myGrid','call','grid','mode','submode','band','satellite','propagation','sent','received','name','state','notes'].map(key => <label key={key}>{key}<input name={key} required={['stationCall','call','mode','band'].includes(key)}/></label>)}
      <label>TX MHz <input name="txHz" type="number" step="any" min="0" defaultValue="0"/></label>
      <label>RX MHz <input name="rxHz" type="number" step="any" min="0" defaultValue="0"/></label>
      <button type="button" disabled={busy || !hub} onClick={() => void run(fillCat)}>USE CAT</button>
      <button type="button" disabled={busy} onClick={() => void run(lookup)}>LOOKUP CALL</button>
      <button disabled={busy}>SAVE QSO</button>
    </form></details>
    {editing && <LogbookEditor key={editing.id} original={editing} busy={busy} onClose={() => setEditing(null)}
      onCommit={(replacement, remove) => run(async () => {
        await stationApi('logbook/mutate', { expected: editing, ...(remove ? { delete: true } : { replacement }) });
        setReconcileId(editing.id); setEditing(null); await search(false); setStatus(remove ? 'QSO deleted' : 'QSO updated');
      })} />}
    <WavelogReconcilePanel key={reconcileId} selectedId={reconcileId} busy={busy} onRun={run} onRefresh={() => search(false)} />
    <LogbookTransfer busy={busy} onRefresh={() => search(false)} onRun={run} onStatus={setStatus} />
    <p role="status">{status}</p>
  </section>;
}
