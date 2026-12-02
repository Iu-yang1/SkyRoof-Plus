import { useEffect, useState } from 'react';
import { deleteSstvLibrary, listSstvLibrary, saveSstvLibrary, type LibraryEntry, type SstvTemplate } from './sstvLibrary';

type Props = {
  image: File | null; template: SstvTemplate;
  onPicture: (file: File) => void; onTemplate: (template: SstvTemplate) => void;
};

export function SstvLibraryPanel({ image, template, onPicture, onTemplate }: Props) {
  const [entries, setEntries] = useState<LibraryEntry[]>([]);
  const [name, setName] = useState('');
  const [selection, setSelection] = useState('');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    let active = true;
    void listSstvLibrary().then(items => { if (active) setEntries(items); })
      .catch(error => { if (active) setStatus(String(error)); });
    return () => { active = false; };
  }, []);
  const selected = entries.find(item => String(item.id) === selection);
  async function change(action: () => Promise<IDBValidKey | undefined>) {
    setBusy(true);
    try {
      const id = await action();
      setEntries(await listSstvLibrary());
      setSelection(id === undefined ? '' : String(id));
      setStatus(id === undefined ? 'Library entry deleted.' : 'Saved in this browser.');
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }
  function load() {
    if (!selected) return;
    if (selected.kind === 'picture') onPicture(selected.file);
    else onTemplate(selected.template);
    setStatus('Loaded ' + selected.name);
  }
  return <details><summary>SSTV PICTURES AND TEMPLATES</summary>
    <p>Local to this browser profile and Station web origin. Nothing is uploaded or transmitted by saving or loading.</p>
    <label>Library name<input value={name} onChange={event => setName(event.target.value)} /></label>
    <button type="button" disabled={busy || !image || !name.trim()} onClick={() => {
      if (image) void change(() => saveSstvLibrary({ kind: 'picture', name: name.trim(), file: image }));
    }}>SAVE PICTURE</button>
    <button type="button" disabled={busy || !name.trim()} onClick={() => void change(() =>
      saveSstvLibrary({ kind: 'template', name: name.trim(), template }))}>SAVE TEMPLATE</button>
    <label>Library entry<select value={selection} onChange={event => setSelection(event.target.value)}>
      <option value="">Select…</option>
      {entries.map(entry => <option key={entry.id} value={entry.id}>{entry.kind}: {entry.name}</option>)}
    </select></label>
    <button type="button" disabled={busy || !selected} onClick={load}>LOAD ENTRY</button>
    <button type="button" disabled={busy || !selected} onClick={() => {
      if (selected) void change(() => deleteSstvLibrary(selected.id));
    }}>DELETE ENTRY</button>
    <p role="status">{status}</p>
  </details>;
}
