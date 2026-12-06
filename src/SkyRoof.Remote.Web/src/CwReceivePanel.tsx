import { useEffect, useRef, useState } from 'react';
import { useCwQso, validCall } from './CwQsoContext';
import { CwHistoryPanel } from './CwHistoryPanel';

type Track = { id: number; associationHintId: number; frequencyHz: number; snrDb: number; driftHzPerSecond: number;
  keying: string; active: boolean; confirmed: boolean };
type Transcript = { trackId: number; associationHintId: number; committedText: string;
  provisionalText: string; lastWindowEndUtc: string };
type CwState = { enabled?: boolean; mode?: string; state: string; sourceEpoch?: number;
  tracks?: Track[]; transcripts?: Transcript[]; inferenceBusy?: boolean;
  completedInferenceWindows?: number; skippedInferenceWindows?: number; lastError?: string };

export function CwReceivePanel({ available }: { available: boolean }) {
  const [state, setState] = useState<CwState>({ state: 'disabled' });
  const [mode, setMode] = useState('DeepCW');
  const [error, setError] = useState('');
  const [changing, setChanging] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const previous = useRef(new Map<string, string>());
  const qso = useCwQso();
  const identity = (track: Track) => (state.sourceEpoch ?? 0) + ':' + (track.associationHintId ? 'H' + track.associationHintId : 'T' + track.id);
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

  async function configure(enabled: boolean) {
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
    </div>
    <CwHistoryPanel available={available} />
    <small>Original CW tracker · eight lanes · provisional text in italics.</small>
  </section>;
}
