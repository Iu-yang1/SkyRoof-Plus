import { useState } from 'react';
import { createSstvExchangeBlob, importSstvExchange } from './sstvExchange';
import type { SstvTemplate } from './sstvLibrary';

type Entry = { id: string; name: string; hasPicture?: boolean; hasTemplate?: boolean };
type Props = { image: File | null; template: SstvTemplate; name: string;
  onPicture: (file: File) => void; onTemplate: (value: SstvTemplate) => void };
const root = '/api/v1/station/sstv-library';
async function check(response: Response) {
  if (!response.ok) throw new Error(await response.text() || 'Station SSTV library unavailable.');
  return response;
}

export function StationSstvLibraryPanel({ image, template, name, onPicture, onTemplate }: Props) {
  const [entries, setEntries] = useState<Entry[]>([]);
  const [selection, setSelection] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');
  async function refresh() {
    const response = await check(await fetch(root, { cache: 'no-store' }));
    const data: { entries?: Entry[] } = await response.json();
    setEntries(data.entries ?? []);
  }
  async function run(action: () => Promise<void>) {
    setBusy(true);
    try { await action(); }
    catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }
  async function save(picture: File | null, layout?: SstvTemplate) {
    const body = await createSstvExchangeBlob(name.trim(), picture, layout);
    const response = await check(await fetch(root, { method: 'POST', body }));
    const entry: Entry = await response.json();
    await refresh();
    setSelection(entry.id);
    setStatus('Saved to shared Station inventory. No TX requested.');
  }
  async function load() {
    const response = await check(await fetch(root + '/' + encodeURIComponent(selection), { cache: 'no-store' }));
    const draft = await importSstvExchange(new File([await response.blob()], 'station.sstv.json'));
    if (draft.template) onTemplate(draft.template);
    if (draft.picture) onPicture(draft.picture);
    setStatus('Loaded from Station. No TX requested.');
  }
  async function remove() {
    const item = entries.find(entry => entry.id === selection);
    if (!item || !window.confirm('Delete ' + item.name + ' from shared Station library?')) return;
    await check(await fetch(root + '/' + encodeURIComponent(selection), { method: 'DELETE' }));
    setSelection('');
    await refresh();
    setStatus('Deleted Station entry.');
  }
  return <fieldset disabled={busy}>
    <legend>SHARED STATION SSTV LIBRARY</legend>
    <small>Explicit saves are shared with Station Desktop. Local browser entries remain separate.</small>
    <button type="button" onClick={() => void run(refresh)}>REFRESH STATION LIBRARY</button>
    <button type="button" disabled={!name.trim() || !image} onClick={() => void run(() => save(image))}>SAVE STATION PICTURE</button>
    <button type="button" disabled={!name.trim() || !template.modeName} onClick={() => void run(() => save(null, template))}>SAVE STATION TEMPLATE</button>
    <button type="button" disabled={!name.trim() || !template.modeName || !image} onClick={() => void run(() => save(image, template))}>SAVE STATION DRAFT</button>
    <label>Station library entry<select aria-label="Station library entry" value={selection} onChange={event => setSelection(event.target.value)}>
      <option value="">Select…</option>
      {entries.map(entry => <option key={entry.id} value={entry.id}>{entry.name}{entry.hasPicture ? ' · picture' : ''}{entry.hasTemplate ? ' · template' : ''}</option>)}
    </select></label>
    <button type="button" disabled={!selection} onClick={() => void run(load)}>LOAD STATION ENTRY</button>
    <button type="button" disabled={!selection} onClick={() => void run(remove)}>DELETE STATION ENTRY</button>
    <p role="status">{status}</p>
  </fieldset>;
}
