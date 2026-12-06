import { useContext, useState } from 'react';
import { StationIdentityContext } from './host';
import { CwQsoProvider, useCwQso, cwSteps, type CwStep } from './CwQsoContext';
import { CwReceivePanel } from './CwReceivePanel';
import { CwTransmitPanel } from './CwTransmitPanel';
import { CwLogReview } from './CwLogReview';
import { cwRecordId, newCwReview, restoreCwReview, type CwReviewDraft } from './cw-qso-workflow';

function Workbench({ available, storageKey }: { available: boolean; storageKey: string }) {
  const qso = useCwQso();
  const [review, setReview] = useState<CwReviewDraft|null>(() => {
    try { return storageKey ? restoreCwReview(sessionStorage.getItem(storageKey)) : null; } catch { return null; }
  });
  const [storageError,setStorageError]=useState(false);
  function updateReview(next:CwReviewDraft|null) {
    setReview(next);
    if (!storageKey) return;
    try { if(next) sessionStorage.setItem(storageKey,JSON.stringify(next)); else sessionStorage.removeItem(storageKey); }
    catch { setStorageError(true); }
  }
  const [loggedGeneration, setLoggedGeneration] = useState<number | null>(null);
  return <section className="cw-workbench">
    <header>CW · QSO WORKSPACE</header>
    <div className="cw-qso-fields">
      <label>CALL<input value={qso.fields.call} maxLength={15} onChange={e => qso.setField('call', e.target.value)} /></label>
      <label>MY CALL<input value={qso.fields.myCall} maxLength={15} onChange={e => qso.setField('myCall', e.target.value)} /></label>
      <label>RST TX<input value={qso.fields.sent} maxLength={3} onChange={e => qso.setField('sent', e.target.value)} /></label>
      <label>RST RX<input value={qso.fields.received} maxLength={3} onChange={e => qso.setField('received', e.target.value)} /></label>
      <label>STEP<select value={qso.step} onChange={e => qso.setStep(e.target.value as CwStep)}>{cwSteps.map(s => <option key={s} value={s}>{s}</option>)}</select></label>
      <button onClick={qso.reset}>NEW QSO</button>
      <button disabled={Boolean(review) || loggedGeneration === qso.generation} onClick={() => updateReview(newCwReview(qso.fields,qso.generation,qso.firstTxRadio,cwRecordId(),new Date().toISOString()))}>{loggedGeneration === qso.generation ? 'LOGGED' : 'LOG…'}</button>
    </div>
    {storageError && <p role="status">Browser draft storage unavailable; keep this review open until saved.</p>}
    {review && <CwLogReview draft={review} available={available} onChange={updateReview}
      onClose={() => updateReview(null)} onSaved={record => {
        setLoggedGeneration(review.generation);
        qso.add('QSO saved', record.call + ' · ' + record.band + ' · ' + record.id);
      }} />}
    <div className="cw-qso-columns">
      <CwReceivePanel available={available} />
      <CwTransmitPanel available={available} />
    </div>
    <details><summary>Activity timeline · UTC ({qso.events.length})</summary>
      <div className="cw-activity">{qso.events.map(e => <div key={e.id}><time>{e.utc.slice(11,19)}Z</time> <strong>{e.kind}</strong> {e.text}</div>)}</div>
    </details>
  </section>;
}
export function CwWorkspace({ available }: { available: boolean }) {
  const station=useContext(StationIdentityContext);
  const key=station?.user?'skyroof.cw.review.v1:'+JSON.stringify([station.stationId??'default',station.user]):'';
  return <CwQsoProvider key={key}><Workbench available={available} storageKey={key} /></CwQsoProvider>;
}
