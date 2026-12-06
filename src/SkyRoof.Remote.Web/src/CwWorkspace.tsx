import { useState } from 'react';
import { CwQsoProvider, useCwQso, cwSteps, type CwStep } from './CwQsoContext';
import { CwReceivePanel } from './CwReceivePanel';
import { CwTransmitPanel } from './CwTransmitPanel';
import { CwLogReview } from './CwLogReview';
import type { CwFields } from './cw-qso-workflow';

function Workbench({ available }: { available: boolean }) {
  const qso = useCwQso();
  const [review, setReview] = useState<{ fields: CwFields; utc: string; generation: number } | null>(null);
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
      <button disabled={Boolean(review) || loggedGeneration === qso.generation} onClick={() => setReview({
        fields: {...qso.fields}, utc: qso.firstTxUtc ?? new Date().toISOString(), generation: qso.generation
      })}>{loggedGeneration === qso.generation ? 'LOGGED' : 'LOG…'}</button>
    </div>
    {review && <CwLogReview fields={review.fields} utc={review.utc} available={available}
      onClose={() => setReview(null)} onSaved={record => {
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
  return <CwQsoProvider><Workbench available={available} /></CwQsoProvider>;
}
