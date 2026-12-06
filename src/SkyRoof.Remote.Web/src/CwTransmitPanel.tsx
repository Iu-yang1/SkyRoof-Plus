import { useContext, useEffect, useRef, useState } from 'react';
import { DeviceHubContext } from './host';
import { cwRadioSnapshot, type CwTrackingSnapshot } from './cw-qso-workflow';
import { useCwMacros } from './CwMacros';
import { useCwQso, expandCwTemplate, prepareCwStep, validateCwText, nextCwStep, type CwStep } from './CwQsoContext';

type Status = { lease: string; mode: string; breakIn: number; transmitting: boolean; wpm: number; actualTxFrequencyHz: number };

export function CwTransmitPanel({ available }: { available: boolean }) {
  const [status, setStatus] = useState<Status | null>(null);
  const [wpm, setWpm] = useState('20');
  const [message, setMessage] = useState('');
  const [feedback, setFeedback] = useState('CW TX · IDLE');
  const [sending, setSending] = useState(false);
  const [editing, setEditing] = useState<number | null>(null);
  const { macros, edit } = useCwMacros();
  const current = useRef<AbortController | null>(null);
  const qso = useCwQso();
  const hub = useContext(DeviceHubContext);
  const latestQso = useRef(qso); latestQso.current = qso;
  const prepared = useRef<{ text: string; step: CwStep; fields: string; generation: number; identityRevision: number } | null>(null);
  const [dirtySpeed, setDirtySpeed] = useState(false);
  const speedEditVersion = useRef(0);
  const speedDirty = useRef(false);
  const [reading, setReading] = useState(false);
  const [stopPending, setStopPending] = useState(false);
  useEffect(() => { setMessage(''); prepared.current = null; }, [qso.generation]);

  useEffect(() => () => current.current?.abort(), []);
  useEffect(() => { if (!available) { current.current?.abort(); setStatus(null); } }, [available]);

  async function read(speed?: number) {
    if (!available || reading) return;
    setReading(true);
    const version = speedEditVersion.current;
    try {
      const response = await fetch('/api/v1/device/cw/' + (speed === undefined ? 'status' : 'speed'), {
        credentials: 'include', ...(speed === undefined ? {} : { method: 'PUT',
          headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ wpm: speed }) })
      });
      if (!response.ok) throw new Error(await response.text());
      const result = await response.json() as Status;
      setStatus(result);
      if (version === speedEditVersion.current && (speed !== undefined || !speedDirty.current)) {
        setWpm(result.wpm.toFixed(1));
        if (speed !== undefined) { speedDirty.current = false; setDirtySpeed(false); }
      }
      if (result.lease === 'IDLE' && !result.transmitting) setStopPending(false);
      setFeedback('CW STATUS · ' + result.lease + (result.transmitting ? ' · TX' : ' · RX'));
    } catch (e) { setFeedback(String(e)); }
    finally { setReading(false); }
  }

  async function send(value: string) {
    if (!available || current.current) return;
    const text = value.trim().toUpperCase();
    try { validateCwText(text); } catch(e) { setFeedback(String(e)); return; }
    const intent = prepared.current;
    const started = new Date().toISOString();
    const sentContext = { call: qso.fields.call, generation: qso.generation, identityRevision: qso.identityRevision };
    qso.add('TX request', text);
    const controller = new AbortController();
    current.current = controller;
    setSending(true); setFeedback('CW TX · ' + text);
    let job: CwTrackingSnapshot | null = null;
    if (hub && !qso.firstTxRadio) void hub.invoke<CwTrackingSnapshot>('GetTrackingJob').then(value => { job=value; }).catch(() => {});
    try {
      const response = await fetch('/api/v1/device/cw/send', {
        method: 'POST', credentials: 'include', signal: controller.signal,
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text })
      });
      if (!response.ok) throw new Error(await response.text());
      const result = await response.json() as { state: string; acceptedUtcMilliseconds?: number; actualTxFrequencyHz?: number };
      setFeedback('CW · ' + result.state);
      latestQso.current.add('TX result', result.state + ' · ' + text);
      const now = latestQso.current;
      if (result.state === 'watchdog-elapsed' && sentContext.call &&
          sentContext.call === now.fields.call && sentContext.generation === now.generation && sentContext.identityRevision === now.identityRevision)
        now.noteAcceptedTx(cwRadioSnapshot(started,result,job));
      if (intent && prepared.current === intent && intent.text === text && intent.step === now.step &&
          intent.generation === now.generation && intent.identityRevision === now.identityRevision && intent.fields === JSON.stringify(now.fields) &&
          result.state === 'watchdog-elapsed') {
        now.setStep(nextCwStep(intent.step)); prepared.current = null;
      }
    } catch (e) {
      setFeedback(controller.signal.aborted ? 'STOP REQUESTED · CHECK RX' : String(e));
      latestQso.current.add('TX result', controller.signal.aborted ? 'Cancelled locally; verify RX' : String(e));
    } finally { current.current = null; setSending(false); }
  }

  function macro(index: number, transmit: boolean) {
    try {
      const text = expandCwTemplate(macros[index], qso.fields);
      prepared.current = null; setMessage(text);
      if (transmit) void send(text);
    } catch (e) { setFeedback(String(e)); }
  }

  function prepare() {
    try {
      const text = prepareCwStep(qso.step, qso.fields);
      prepared.current = { text, step: qso.step, fields: JSON.stringify(qso.fields), generation: qso.generation, identityRevision: qso.identityRevision };
      setMessage(text);
    } catch (e) { setFeedback(String(e)); }
  }
  function stop() {
    if (!current.current) return;
    setStopPending(true); qso.add('TX', 'STOP requested — verify RX');
    current.current.abort();
  }
  return <section className="cw-transmit-panel" tabIndex={0} onKeyDown={e => {
    if (!available) return;
    if (e.key === 'Escape' && sending) { e.preventDefault(); if (!e.repeat) stop(); return; }
    if (e.ctrlKey && e.key === 'Enter') { e.preventDefault(); if (!e.repeat) void send(message); return; }
    if (e.ctrlKey || e.altKey || e.metaKey || !/^F[1-8]$/.test(e.key)) return;
    e.preventDefault(); if (!e.repeat) macro(Number(e.key.slice(1)) - 1, e.shiftKey);
  }}>
    <header>CW · TRANSMIT</header>
    <label>KEY SPEED WPM <input type="number" min="6" max="48" step="0.1" value={wpm}
      onChange={e => {setWpm(e.target.value); speedEditVersion.current++; speedDirty.current = true; setDirtySpeed(true);}} /></label>
    <button disabled={!available || sending || reading} onClick={() => void read()}>READ CW STATUS</button>
    <button disabled={!available || sending || reading || Number(wpm) < 6 || Number(wpm) > 48} onClick={() => void read(Number(wpm))}>SET WPM</button>
    {status && <p>{status.mode} · BK-IN {['OFF','SEMI','FULL'][status.breakIn]} · {status.wpm.toFixed(1)} WPM · {status.actualTxFrequencyHz || '—'} Hz</p>}
    <button disabled={qso.step === 'Review'} onClick={prepare}>PREPARE {qso.step.toUpperCase()}</button>
    <label>CW DRAFT <input maxLength={30} value={message} onChange={e => setMessage(e.target.value.toUpperCase())} /></label>
    <small>{message.length}/30 · {dirtySpeed ? 'WPM edit pending' : status ? 'Actual ' + status.wpm.toFixed(1) + ' WPM' : 'Read WPM'}</small>
    <button disabled={!available || sending || !message.trim()} onClick={() => void send(message)}>SEND CW</button>
    <button disabled={!sending} className="cw-stop" onClick={stop}>STOP CW TX</button>
    <div className="cw-macro-grid">{macros.map((m, i) =>
      <button key={i} title={m || 'Right click to edit'} disabled={!available}
        onContextMenu={e => { e.preventDefault(); setEditing(i); }}
        onClick={e => macro(i, e.shiftKey)}>F{i + 1} {m.slice(0, 10)}</button>
    )}</div>
    {editing !== null && <label>EDIT F{editing + 1} <input maxLength={128} value={macros[editing]}
      onChange={e => edit(editing, e.target.value.toUpperCase())} /><button onClick={() => setEditing(null)}>DONE</button></label>}
    <p role="status">{stopPending ? 'STOP NOT VERIFIED · READ CW STATUS · ' : ''}{feedback}</p>
    <small>Hardware CW keyer · F1–F8 load, Shift sends · presets saved in this browser.</small>
  </section>;
}
