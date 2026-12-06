import { useContext, useRef, useState, type FormEvent } from 'react';
import { DeviceHubContext, type DeviceReadback } from './host';
import { stationApi } from './stationApi';
import { buildCwLogRecord, type CwFields } from './cw-qso-workflow';

type Record = ReturnType<typeof buildCwLogRecord>;
type Props = { fields: CwFields; utc: string; available: boolean; onClose: () => void; onSaved: (record: Record) => void };

export function CwLogReview({ fields, utc, available, onClose, onSaved }: Props) {
  const hub = useContext(DeviceHubContext);
  const form = useRef<HTMLFormElement>(null);
  const inFlight = useRef(false);
  const [id] = useState(() => Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2, '0')).join(''));
  const [attempt, setAttempt] = useState<Record | null>(null);
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState(false);
  const [feedback, setFeedback] = useState('Not logged. Verify the radio context for this QSO.');

  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!available || inFlight.current || saved) return;
    let record: Record;
    try {
      const data = new FormData(e.currentTarget);
      const value = (name: string) => String(data.get(name) ?? '');
      record = attempt ?? buildCwLogRecord({ call: value('call'), myCall: value('myCall'),
        sent: value('sent'), received: value('received') }, { id, utc: value('utc'), band: value('band'),
        satellite: value('satellite'), txMHz: value('txMHz'), rxMHz: value('rxMHz'), myGrid: value('myGrid') });
    } catch (error) { setFeedback(String(error)); return; }
    inFlight.current = true; setBusy(true); setAttempt(record);
    try {
      const response = await stationApi<Record>('logbook/save', record);
      if (response.id !== record.id) throw new Error('Station did not acknowledge this QSO ID.');
      setSaved(true); setFeedback('QSO saved to Station · ' + response.id); onSaved(record);
    } catch (error) { setFeedback(String(error) + ' · Retry sends the identical QSO ID and payload.'); }
    finally { inFlight.current = false; setBusy(false); }
  }

  async function useCat() {
    if (!hub || inFlight.current || attempt) return;
    inFlight.current = true; setBusy(true);
    try {
      const radio = await hub.invoke<DeviceReadback>('GetCatReadback');
      for (const [name, hz] of [['txMHz', radio.TxFrequencyHz], ['rxMHz', radio.RxFrequencyHz]] as const) {
        const input = form.current?.elements.namedItem(name) as HTMLInputElement | null;
        if (input && Number.isFinite(hz) && hz > 0) input.value = String(hz / 1e6);
      }
      setFeedback('Current CAT frequencies loaded, not historical TX frequencies. Verify band and satellite.');
    } catch (error) { setFeedback(String(error)); }
    finally { inFlight.current = false; setBusy(false); }
  }

  return <section className="cw-log-review" aria-label="CW QSO log review">
    <strong>CW QSO REVIEW · {saved ? 'SAVED' : 'NOT CONFIRMED'}</strong>
    <form ref={form} onSubmit={e => void save(e)}>
      <fieldset disabled={Boolean(attempt) || busy}>
        <label>CALL<input name="call" defaultValue={fields.call} maxLength={15} required /></label>
        <label>MY CALL<input name="myCall" defaultValue={fields.myCall} maxLength={15} required /></label>
        <label>RST TX<input name="sent" defaultValue={fields.sent} maxLength={3} /></label>
        <label>RST RX<input name="received" defaultValue={fields.received} maxLength={3} /></label>
        <label>UTC<input name="utc" type="datetime-local" step="1" defaultValue={utc.slice(0,19)} required /></label>
        <label>BAND<input name="band" placeholder="e.g. 70cm (TX band)" required /></label>
        <label>SATELLITE<input name="satellite" placeholder="Blank for terrestrial" /></label>
        <label>MY GRID<input name="myGrid" /></label>
        <label>TX MHz<input name="txMHz" type="number" min="0" step="any" /></label>
        <label>RX MHz<input name="rxMHz" type="number" min="0" step="any" /></label>
      </fieldset>
      <button type="button" disabled={!available || !hub || busy || Boolean(attempt)} onClick={() => void useCat()}>USE CURRENT CAT</button>
      <button type="submit" disabled={!available || busy || saved}>{attempt ? 'RETRY SAME QSO' : 'SAVE QSO'}</button>
      <button type="button" disabled={busy} onClick={() => {
        if (!attempt || saved || window.confirm('The Station may already have saved this QSO. Close this retry draft anyway?')) onClose();
      }}>{saved ? 'CLOSE' : 'CANCEL'}</button>
    </form>
    <p role="status">{feedback}</p>
    <small>Review is independent of RX selection and New QSO. Save never transmits or tunes the radio.</small>
  </section>;
}
