import { useState } from 'react';

type Field = { process: string; key: string; value: string | null; secret: boolean; configured: boolean };
type Edit = { process: string; key: string; value: string | null };
type Snapshot = { revision: string; fields: Field[]; restartRequired: boolean };

async function configuration(edit?: ({ revision: string } & Edit) | { revision: string; edits: Edit[] }): Promise<Snapshot> {
  const response = await fetch('/api/v1/admin/hardware/' + (edit && 'edits' in edit ? 'batch' : ''), {
    credentials: 'include', cache: 'no-store',
    ...(edit ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(edit) } : {})
  });
  if (!response.ok) {
    const body = await response.json().catch(() => null) as { error?: string; title?: string } | null;
    throw new Error(body?.error || body?.title || 'Hardware configuration HTTP ' + response.status);
  }
  return await response.json() as Snapshot;
}

export function HardwareConfigurationPanel() {
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const [index, setIndex] = useState(0);
  const [value, setValue] = useState('');
  const [staged, setStaged] = useState<Edit[]>([]);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('Load persisted configuration (Administrator).');
  const selected = snapshot?.fields[index];

  function select(next: Snapshot, fieldIndex: number) {
    setSnapshot(next); setIndex(fieldIndex); setValue(next.fields[fieldIndex]?.value ?? '');
  }

  async function load() {
    setBusy(true);
    try { select(await configuration(), 0); setStaged([]); setStatus('Saved configuration loaded.'); }
    catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  async function save(remove: boolean) {
    if (!snapshot || !selected) return;
    setBusy(true);
    try {
      const updated = await configuration({ revision: snapshot.revision, process: selected.process,
        key: selected.key, value: remove ? null : value });
      select(updated, index);
      setStatus('Saved. Restart the station service to apply; live hardware has not changed.');
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  function stage(remove: boolean) {
    if (!selected) return;
    setStaged(old => [...old.filter(item => item.process !== selected.process || item.key !== selected.key),
      { process: selected.process, key: selected.key, value: remove ? null : value }]);
    if (selected.secret) setValue('');
  }

  async function commitStaged() {
    if (!snapshot || !staged.length) return;
    setBusy(true);
    try {
      select(await configuration({ revision: snapshot.revision, edits: staged }), index);
      setStaged([]);
      setStatus('Saved. Restart the station service to apply; live hardware has not changed.');
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  return <section className="panel">
    <header>Persistent hardware configuration</header>
    <button disabled={busy} onClick={() => void load()}>LOAD HARDWARE CONFIG</button>
    {snapshot && selected && <fieldset disabled={busy}>
      <label>Hardware field<select value={index} onChange={e => select(snapshot, Number(e.target.value))}>
        {snapshot.fields.map((field, i) => <option key={field.process + field.key} value={i}>{field.process} · {field.key}</option>)}
      </select></label>
      <label>Hardware value<input type={selected.secret ? 'password' : 'text'} autoComplete="off"
        value={value} onChange={e => setValue(e.target.value)}
        placeholder={selected.secret && selected.configured ? 'Configured; enter replacement' : 'Not configured'} /></label>
      <button disabled={staged.length > 0 || (selected.secret && !value)} onClick={() => void save(false)}>SAVE HARDWARE VALUE</button>{' '}
      <button disabled={staged.length > 0 || !selected.configured} onClick={() => void save(true)}>REMOVE HARDWARE VALUE</button>
      <div>
        <button disabled={selected.secret && !value} onClick={() => stage(false)}>STAGE VALUE</button>{' '}
        <button onClick={() => stage(true)}>STAGE REMOVE</button>
        <ul>{staged.map(item => <li key={item.process + item.key}>{item.process} · {item.key}: {item.value === null ? 'Remove' : item.key.endsWith('_PASSWORD') ? 'Replacement' : item.value}
          <button onClick={() => setStaged(old => old.filter(x => x !== item))}>Undo</button></li>)}</ul>
        <button disabled={!staged.length} onClick={() => void commitStaged()}>SAVE STAGED CONFIG</button>{' '}
        <button disabled={!staged.length} onClick={() => setStaged([])}>DISCARD STAGED CONFIG</button>
      </div>
      <p>Configuration is shared with the desktop service editor. Restart the service separately to apply. Reload after a concurrent edit.</p>
    </fieldset>}
    <p role="status">{status}</p>
  </section>;
}
