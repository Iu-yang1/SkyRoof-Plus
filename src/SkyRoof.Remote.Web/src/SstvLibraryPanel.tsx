import { useEffect, useState } from 'react';
import { exportSstvExchange, importSstvExchange } from './sstvExchange';
import { StationSstvLibraryPanel } from './StationSstvLibraryPanel';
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
  async function transfer(file?: File) {
    setBusy(true);
    try {
      if (file) {
        const draft = await importSstvExchange(file);
        if (draft.template) onTemplate(draft.template);
        if (draft.picture) onPicture(draft.picture);
        setName(draft.name);
        setStatus('Imported into editor. Save to library if desired.');
      } else {
        await exportSstvExchange(name.trim() || 'SSTV', image, template);
        setStatus('Portable SSTV exchange exported.');
      }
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
    <label>Library entry<select aria-label="Local library entry" value={selection} onChange={event => setSelection(event.target.value)}>
      <option value="">Select…</option>
      {entries.map(entry => <option key={entry.id} value={entry.id}>{entry.kind}: {entry.name}</option>)}
    </select></label>
    <button type="button" disabled={busy || !selected} onClick={load}>LOAD ENTRY</button>
    <button type="button" disabled={busy || !selected} onClick={() => {
      if (selected) void change(() => deleteSstvLibrary(selected.id));
    }}>DELETE ENTRY</button>
    <button type="button" disabled={busy || !template.modeName} onClick={() => void transfer()}>EXPORT SSTV EXCHANGE</button>
    <label>Import SSTV exchange<input type="file" accept=".json,.sstv.json,application/json" disabled={busy}
      onChange={event => { const file = event.target.files?.[0]; event.target.value = ''; if (file) void transfer(file); }} /></label>
    <p role="status">{status}</p>
    <StationSstvLibraryPanel image={image} template={template} name={name} onPicture={onPicture} onTemplate={onTemplate} />
  </details>;
}
