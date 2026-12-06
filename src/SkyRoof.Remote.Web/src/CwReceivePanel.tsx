import { useContext, useEffect, useRef, useState } from 'react';
import { DeviceHubContext, DeviceOperation, type DeviceReadback } from './host';
import { cwSampleRf, cwRecordId } from './cw-qso-workflow';
import { useCwQso, validCall } from './CwQsoContext';
import { CwHistoryPanel } from './CwHistoryPanel';

type Track = { id: number; associationHintId: number; frequencyHz: number; snrDb: number; driftHzPerSecond: number;
  keying: string; active: boolean; confirmed: boolean; ambiguous?: boolean; lastSeenUtc?: string };
type Transcript = { trackId: number; associationHintId: number; committedText: string;
  provisionalText: string; lastWindowEndUtc: string };
type CwState = { enabled?: boolean; mode?: string; state: string; sourceEpoch?: number;
  sessionId?: string; tracks?: Track[]; transcripts?: Transcript[]; inferenceBusy?: boolean;
  completedInferenceWindows?: number; skippedInferenceWindows?: number; lastError?: string };

function trackIdentity(s:CwState,track:Track) {
  return (s.sessionId??s.sourceEpoch??0)+':'+(track.associationHintId?'H'+track.associationHintId:'T'+track.id);
}
async function awaitFreshTrack(selected:string,delay:number,earliest:number,signal:AbortSignal) {
  const until=performance.now()+Math.max(3000,delay+2000);
  while(performance.now()<until) {
    signal.throwIfAborted();
    const response=await fetch('/api/v1/dsp/cw',{credentials:'include',cache:'no-store',signal});
    if(!response.ok)throw new Error('CW result HTTP '+response.status);
    const latest=await response.json() as CwState;
    const track=latest.tracks?.find(t=>trackIdentity(latest,t)===selected);
    const epoch=Date.parse(track?.lastSeenUtc??'')-delay;
    if(track?.active&&track.confirmed&&!track.ambiguous&&epoch>=earliest)return {track,epoch};
    await new Promise(resolve=>setTimeout(resolve,100));
  }
  throw new Error('No fresh CW sample for selected lane.');
}

export function CwReceivePanel({ available }: { available: boolean }) {
  const [state, setState] = useState<CwState>({ state: 'disabled' });
  const [mode, setMode] = useState('DeepCW');
  const [error, setError] = useState('');
  const [changing, setChanging] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const hub = useContext(DeviceHubContext);
  const [normalSide, setNormalSide] = useState('');
  const [afDelay, setAfDelay] = useState('');
  const [pitchOverride, setPitchOverride] = useState('');
  const [tuning, setTuning] = useState(false);
  const [tuneStatus, setTuneStatus] = useState('');
  const tuneRequest = useRef<AbortController | null>(null);
  useEffect(() => () => tuneRequest.current?.abort(), []);
  useEffect(() => { if (!available) tuneRequest.current?.abort(); }, [available]);
  const previous = useRef(new Map<string, string>());
  const qso = useCwQso();
  const identity = (track: Track) => trackIdentity(state, track);
  const transcript = (track: Track) => state.transcripts?.find(t => track.associationHintId ?
    t.associationHintId === track.associationHintId : !t.associationHintId && t.trackId === track.id);
  const lane = available ? state.tracks?.find(t => identity(t) === selected) : undefined;
  const detail = lane ? transcript(lane) : undefined;
  const committed = detail?.committedText ?? '';
  const candidate = committed.toUpperCase().match(/[A-Z0-9/]+/g)?.filter(validCall).at(-1);
  useEffect(() => {
    if (!available) { setSelected(null); previous.current.clear(); }
  }, [available]);
  useEffect(() => {
    if (!selected || !lane || !committed) return;
    const old = previous.current.get(selected) ?? '';
    if (old === committed) return;
    previous.current.set(selected, committed);
    if (previous.current.size > 64) previous.current.delete(previous.current.keys().next().value!);
    qso.add('RX', committed.startsWith(old) ? committed.slice(old.length) : committed);
  }, [selected, committed, lane, qso]);
  useEffect(() => {
    if (!available) return;
    const abort = new AbortController();
    let busy = false;
    async function poll() {
      if (busy || abort.signal.aborted) return;
      busy = true;
      try {
        const response = await fetch('/api/v1/dsp/cw', { credentials: 'include', signal: abort.signal });
        if (!response.ok) throw new Error('CW HTTP ' + response.status);
        const data = await response.json() as CwState;
        if (!abort.signal.aborted) { setState(data); setError(''); }
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { busy = false; }
    }
    void poll();
    const timer = window.setInterval(() => { void poll(); }, 500);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [available]);

  async function tune() {
    if (!hub || !available || !selected || !lane?.active || !lane.confirmed || lane.ambiguous || tuneRequest.current) return;
    const side = Number(normalSide), delay = Number(afDelay);
    if (!afDelay.trim() || !Number.isFinite(delay) || delay < 0 || delay > 10000 || ![1,-1].includes(side)) {
      setTuneStatus('Set actual CW Normal Side and measured AF delay in Tune settings.'); return;
    }
    const controller = new AbortController();
    tuneRequest.current = controller; setTuning(true);
    type Job = { JobId: string; Running: boolean; CelestialTarget?: string; ActiveRadioLink?: object | null };
    const check = () => { if (controller.signal.aborted) throw new Error('Tune cancelled'); };
    try {
      setTuneStatus('Reading radio pitch and RX coordinate…');
      let pitch: number;
      try {
        const reply = await hub.invoke<{ Value: string }>('ReadRadioParameter', {Parameter:'CW_PITCH', Sub:false, Value:'', Range:0, Edge:0});
        pitch = Number(reply.Value);
      } catch (e) {
        if (!pitchOverride.trim()) throw e;
        pitch = Number(pitchOverride);
      }
      if (!Number.isFinite(pitch) || pitch <= 0) throw new Error('Invalid CW pitch.');
      const job = await hub.invoke<Job>('GetTrackingJob');
      const before = await hub.invoke<DeviceReadback>('GetCatReadback');
      if (before.ActualPtt || before.ActiveTransactionId) throw new Error('Wait for RX.');
      const {track:observed,epoch:rfUtc}=await awaitFreshTrack(selected,delay,before.RxReadbackUtcMilliseconds,controller.signal);
      const after = await hub.invoke<DeviceReadback>('GetCatReadback');
      check();
      const rf = cwSampleRf(observed.frequencyHz, pitch, side, rfUtc, before, after);
      const currentJob = await hub.invoke<Job>('GetTrackingJob');
      check();
      if(currentJob.JobId!==job.JobId || currentJob.Running!==job.Running ||
         JSON.stringify(currentJob.ActiveRadioLink)!==JSON.stringify(job.ActiveRadioLink))
        throw new Error('Tracking link changed; select another observation.');
      if (job.Running) {
        if (!job.ActiveRadioLink || job.CelestialTarget) throw new Error('CW RIT needs a satellite radio link.');
        const result = await hub.invoke<{ Phase:string }>('TuneTrackingJob', {
          JobId:job.JobId, CwSampleRfHz:rf, CwSampleUtcMilliseconds:Math.round(rfUtc), ExpectedCwLink:job.ActiveRadioLink
        });
        setTuneStatus('RX RIT requested · '+result.Phase+' · verify next AF observation');
      } else {
        const result = await hub.invoke<DeviceReadback>('ExecuteCatCommand', {
          TransactionId:cwRecordId(), Operation:DeviceOperation.RxFrequency, FrequencyHz:Math.round(rf)
        });
        setTuneStatus('RX readback '+result.RxFrequencyHz+' Hz · verify next AF observation');
      }
      qso.add('RX tune', rf.toFixed(1)+' Hz · pitch '+pitch+' Hz');
    } catch(e) { setTuneStatus(String(e)); }
    finally { tuneRequest.current=null;setTuning(false); }
  }

  async function configure(enabled: boolean) {
    tuneRequest.current?.abort();
    setChanging(true);
    try {
      const response = await fetch('/api/v1/dsp/cw', { method: 'PUT', credentials: 'include',
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ enabled, mode }) });
      if (!response.ok) throw new Error('CW configuration HTTP ' + response.status);
      setState({ state: enabled ? 'waiting-for-audio' : 'disabled', enabled, mode });
      setError('');
    } catch (e) { setError(String(e)); }
    finally { setChanging(false); }
  }

  return <section className="cw-receive-panel">
    <header>CW · MULTI-LANE RECEIVE</header>
    <div className="audio-buttons">
      <select aria-label="CW decoder" value={mode} onChange={e => setMode(e.target.value)}>
        <option value="DeepCW">DeepCW / ONNX</option><option value="NewCW">New CW / HSMM</option>
      </select>
      <button disabled={!available || changing} onClick={() => void configure(true)}>START / APPLY</button>
      <button disabled={!available || changing} onClick={() => void configure(false)}>STOP CW</button>
    </div>
    <p>{available ? `CW · ${state.mode ?? mode} · ${state.state}` : 'CW · NO STATION LINK'}
      {state.inferenceBusy ? ' · DECODING' : ''}</p>
    {(error || state.lastError) && <p role="status">{error || state.lastError}</p>}
    {state.state === 'NotInstalled' && <small>DeepCW model is not installed on the DSP host. New CW works without a model.</small>}
    <div className="readout">Decoded windows {state.completedInferenceWindows ?? 0} · skipped {state.skippedInferenceWindows ?? 0}</div>
    <table><thead><tr><th>AF Hz</th><th>Peak dB</th><th>State</th><th>Transcript</th></tr></thead>
      <tbody>{(available ? state.tracks ?? [] : []).map(track => {
        const text = transcript(track);
        const key = identity(track);
        return <tr key={track.id} className={selected === key ? 'cw-lane-selected' : ''}>
          <td><button aria-pressed={selected === key} onClick={() => setSelected(key)}>{track.frequencyHz.toFixed(1)}</button></td><td>{track.snrDb.toFixed(1)}</td>
          <td>{track.keying}{track.active ? ' · RX' : ''}</td>
          <td>{text?.committedText}<i>{text?.provisionalText}</i></td>
        </tr>;
      })}</tbody></table>
    <div className="cw-selected-rx" aria-label="Selected CW transcript">
      <strong>{lane ? lane.frequencyHz.toFixed(1) + ' Hz' : 'Select a lane'}</strong>
      <pre>{committed}<i>{detail?.provisionalText}</i></pre>
      <button disabled={!lane?.active || !lane.confirmed || !candidate} onClick={() => candidate && qso.setField('call', candidate)}>USE CALL {candidate ?? ''}</button>
      <button disabled={!available || !lane?.active || !lane.confirmed || lane.ambiguous || tuning} onClick={() => void tune()}>{tuning?'MEASURING RX…':'TUNE RX'}</button>
      {tuning && <button onClick={()=>tuneRequest.current?.abort()}>CANCEL TUNE</button>}
      <details><summary>Tune settings</summary>
        <label>CW Normal Side<select value={normalSide} onChange={e=>setNormalSide(e.target.value)}><option value="">Confirm on radio</option><option value="1">USB</option><option value="-1">LSB</option></select></label>
        <label>Measured AF delay ms<input type="number" min="0" step="any" value={afDelay} onChange={e=>setAfDelay(e.target.value)} /></label>
        <label>Pitch fallback Hz (if CAT unsupported)<input type="number" min="1" value={pitchOverride} onChange={e=>setPitchOverride(e.target.value)} /></label>
        <small>Use radio AF from this receiver only. CW-R reverses Normal Side. Native SDR mixed AF is not this profile.</small>
      </details>
      <p role="status">{tuneStatus}</p>
    </div>
    <CwHistoryPanel available={available} />
    <small>Original CW tracker · eight lanes · provisional text in italics.</small>
  </section>;
}
