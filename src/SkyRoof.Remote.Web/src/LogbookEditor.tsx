import { useState, type FormEvent } from 'react';

export type QsoRecordDto = {
  id: string; call: string; utcMilliseconds: string; mode?: string; band?: string; sent?: string; received?: string;
  grid?: string; name?: string; state?: string; stationCall?: string; myGrid?: string; submode?: string;
  satellite?: string; propagation?: string; notes?: string; txHz?: string; rxHz?: string;
  extraAdifFields?: { [key: string]: string }; extraAdifTypes?: { [key: string]: string };
};

type Props = { original: QsoRecordDto; busy: boolean; onClose: () => void;
  onCommit: (replacement: QsoRecordDto | null, remove: boolean) => Promise<void> };
const keys = ['stationCall','myGrid','call','grid','mode','submode','band','satellite','propagation','sent','received','name','state','notes'] as const;

export function LogbookEditor({ original, busy, onClose, onCommit }: Props) {
  const [deleteConfirmed, setDeleteConfirmed] = useState(false);
  function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const replacement = { ...original };
    for (const key of keys) replacement[key] = String(form.get(key) ?? '');
    const utc = Date.parse(String(form.get('utc')) + 'Z');
    if (Math.floor(utc / 1000) !== Math.floor(Number(original.utcMilliseconds) / 1000))
      replacement.utcMilliseconds = String(utc);
    replacement.txHz = String(Math.round(Number(form.get('txHz')) * 1e6));
    replacement.rxHz = String(Math.round(Number(form.get('rxHz')) * 1e6));
    replacement.extraAdifFields = { ...original.extraAdifFields };
    replacement.extraAdifTypes = { ...original.extraAdifTypes };
    for (const key of ['QSL_SENT','QSL_RCVD']) {
      const value = String(form.get(key) ?? '');
      if (value) replacement.extraAdifFields[key] = value;
      else { delete replacement.extraAdifFields[key]; delete replacement.extraAdifTypes[key]; }
    }
    void onCommit(replacement, false);
  }
  return <section aria-label="Edit selected QSO">
    <h4>EDIT QSO · {original.call}</h4>
    <form onSubmit={save}>
      <label>UTC <input name="utc" type="datetime-local" step="1" defaultValue={new Date(Number(original.utcMilliseconds)).toISOString().slice(0,19)} required /></label>
      {keys.map(key => <label key={key}>{key}<input name={key} defaultValue={original[key] ?? ''} required={['stationCall','call','mode','band'].includes(key)} /></label>)}
      <label>TX MHz <input name="txHz" type="number" min="0" step="any" defaultValue={Number(original.txHz ?? 0)/1e6}/></label>
      <label>RX MHz <input name="rxHz" type="number" min="0" step="any" defaultValue={Number(original.rxHz ?? 0)/1e6}/></label>
      {(['QSL_SENT','QSL_RCVD'] as const).map(key => <label key={key}>{key} <select name={key} defaultValue={original.extraAdifFields?.[key] ?? ''}>
        {(key === 'QSL_SENT' ? ['', 'Y','N','R','Q','I'] : ['', 'Y','N','R','I','V']).map(value => <option key={value} value={value}>{value || 'Unspecified'}</option>)}
      </select></label>)}
      <button disabled={busy}>SAVE CHANGES</button>
      <button type="button" disabled={busy} onClick={onClose}>CANCEL</button>
    </form>
    <label><input type="checkbox" checked={deleteConfirmed} onChange={e => setDeleteConfirmed(e.target.checked)}/>Delete this Station QSO</label>
    <button disabled={busy || !deleteConfirmed} onClick={() => void onCommit(null, true)}>DELETE QSO</button>
    <small>Existing ADIF extension fields are preserved. Conflicting edits require a reload.</small>
  </section>;
}
