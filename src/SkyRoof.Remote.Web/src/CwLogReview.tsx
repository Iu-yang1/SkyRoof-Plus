import { useContext, useRef, useState, type FormEvent } from 'react';
import { DeviceHubContext, type DeviceReadback } from './host';
import { stationApi } from './stationApi';
import { buildCwLogRecord, cwTxBand, type CwReviewDraft } from './cw-qso-workflow';

type Record = ReturnType<typeof buildCwLogRecord>;
type Props = { draft: CwReviewDraft; available: boolean; onChange: (draft:CwReviewDraft)=>void; onClose:()=>void; onSaved:(record:Record)=>void };

export function CwLogReview({ draft, available, onChange, onClose, onSaved }: Props) {
  const hub = useContext(DeviceHubContext);
  const inFlight = useRef(false);
  const [busy,setBusy]=useState(false);
  const [feedback,setFeedback]=useState(draft.saved?'QSO saved to Station · '+draft.id:
    draft.attempt?'Previous save unconfirmed. Retry the same QSO.':'Not logged. Verify the radio context for this QSO.');
  const {fields,attempt,saved}=draft;
  function edit(name:'utc'|'band'|'satellite'|'txMHz'|'rxMHz'|'myGrid', value:string) { onChange({...draft,[name]:value}); }
  function editField(name:keyof typeof fields,value:string) { onChange({...draft,fields:{...fields,[name]:value}}); }
  async function save(e:FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!available||inFlight.current||saved) return;
    let record:Record;
    try { record=attempt??buildCwLogRecord(fields,{...draft,utc:draft.utc.slice(0,19)}); }
    catch(error) {setFeedback(String(error));return;}
    inFlight.current=true;setBusy(true);
    const pending={...draft,attempt:record};
    onChange(pending);
    try {
      const response=await stationApi<Record>('logbook/save',record);
      if(response.id!==record.id)throw new Error('Station did not acknowledge this QSO ID.');
      onChange({...pending,saved:true});setFeedback('QSO saved to Station · '+response.id);onSaved(record);
    } catch(error) {setFeedback(String(error)+' · Retry sends the identical QSO ID and payload.');}
    finally {inFlight.current=false;setBusy(false);}
  }
  async function useCat() {
    if(!hub||inFlight.current||attempt)return;
    inFlight.current=true;setBusy(true);
    try {
      const radio=await hub.invoke<DeviceReadback>('GetCatReadback');
      onChange({...draft,txMHz:radio.TxFrequencyHz>0?String(radio.TxFrequencyHz/1e6):draft.txMHz,
        rxMHz:radio.RxFrequencyHz>0?String(radio.RxFrequencyHz/1e6):draft.rxMHz,band:cwTxBand(radio.TxFrequencyHz)||draft.band});
      setFeedback('Current CAT frequencies loaded, not historical TX frequencies. Verify band and satellite.');
    }catch(error){setFeedback(String(error));}
    finally{inFlight.current=false;setBusy(false);}
  }
  async function resolveSatellite() {
    if(!draft.norad||inFlight.current||attempt)return;
    inFlight.current=true;setBusy(true);
    try {
      const response=await fetch('/api/v1/catalog/satellites?q='+draft.norad,{credentials:'include'});
      if(!response.ok)throw new Error('Catalog HTTP '+response.status);
      const entries=await response.json() as {norad:number;name:string}[];
      const match=entries.find(x=>x.norad===draft.norad);
      if(!match)throw new Error('No exact NORAD catalog match.');
      onChange({...draft,satellite:match.name});setFeedback('Catalog name loaded; confirm ADIF satellite name.');
    }catch(error){setFeedback(String(error));}
    finally{inFlight.current=false;setBusy(false);}
  }
  return <section className="cw-log-review" aria-label="CW QSO log review">
    <strong>CW QSO REVIEW · {saved?'SAVED':'NOT CONFIRMED'}</strong>
    <form onSubmit={e=>void save(e)}>
      <fieldset disabled={Boolean(attempt)||busy}>
        <label>CALL<input value={fields.call} onChange={e=>editField('call',e.target.value)} maxLength={15} required /></label>
        <label>MY CALL<input value={fields.myCall} onChange={e=>editField('myCall',e.target.value)} maxLength={15} required /></label>
        <label>RST TX<input value={fields.sent} onChange={e=>editField('sent',e.target.value)} maxLength={3} /></label>
        <label>RST RX<input value={fields.received} onChange={e=>editField('received',e.target.value)} maxLength={3} /></label>
        <label>UTC<input type="datetime-local" step="1" value={draft.utc.slice(0,19)} onChange={e=>edit('utc',e.target.value)} required /></label>
        <label>BAND<input value={draft.band} onChange={e=>edit('band',e.target.value)} placeholder="e.g. 70cm (TX band)" required /></label>
        <label>SATELLITE<input value={draft.satellite} onChange={e=>edit('satellite',e.target.value)} placeholder="Blank for terrestrial" /></label>
        <label>MY GRID<input value={draft.myGrid} onChange={e=>edit('myGrid',e.target.value)} /></label>
        <label>TX MHz<input type="number" min="0" step="any" value={draft.txMHz} onChange={e=>edit('txMHz',e.target.value)} /></label>
        <label>RX MHz<input type="number" min="0" step="any" value={draft.rxMHz} onChange={e=>edit('rxMHz',e.target.value)} /></label>
      </fieldset>
      {Boolean(draft.norad) && <button type="button" disabled={!available||busy||Boolean(attempt)} onClick={()=>void resolveSatellite()}>RESOLVE NORAD {draft.norad}</button>}
      <button type="button" disabled={!available||!hub||busy||Boolean(attempt)} onClick={()=>void useCat()}>USE CURRENT CAT</button>
      <button type="submit" disabled={!available||busy||saved}>{attempt?'RETRY SAME QSO':'SAVE QSO'}</button>
      <button type="button" disabled={busy} onClick={()=>{
        if(!attempt||saved||window.confirm('The Station may already have saved this QSO. Close this retry draft anyway?'))onClose();
      }}>{saved?'CLOSE':'CANCEL'}</button>
    </form>
    <p role="status">{feedback}</p>
    <small>Review is independent of RX selection and New QSO. Save never transmits or tunes the radio.</small>
  </section>;
}
