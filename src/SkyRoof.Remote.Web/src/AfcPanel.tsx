import { useEffect, useState } from 'react';
import { stationApi } from './stationApi';

type Afc = { running?: boolean; detail?: string; samples?: string; afc?: { state?: string; correctionHz?: number; observedHz?: number; confidence?: number; calibrationState?: string }; spectrum?: { relativeDb?: number[] } };
type Job = { jobId?: string; running?: boolean };
type Endpoints = { endpoints?: { id: string; name: string; detail?: string; sampleRate?: number }[] };

export function AfcPanel() {
  const [state, setState] = useState<Afc>({});
  const [job, setJob] = useState<Job>({});
  const [mode, setMode] = useState('FM');
  const [control, setControl] = useState('Assist');
  const [sign, setSign] = useState(0);
  const [target, setTarget] = useState(0);
  const [max, setMax] = useState(1000);
  const [preset, setPreset] = useState('Balanced');
  const [pilot, setPilot] = useState(false);
  const [calibrate, setCalibrate] = useState(false);
  const [endpoints, setEndpoints] = useState<Endpoints>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  useEffect(() => {
    let closed = false, pending = false;
    async function poll() {
      if (closed || pending) return;
      pending = true;
      try {
        const [a, j] = await Promise.all([stationApi<Afc>('afc/status'), stationApi<Job>('tracking/status')]);
        if (!closed) { setState(a); setJob(j); }
      } catch (e) { if (!closed) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 1000);
    return () => { closed = true; window.clearInterval(timer); };
  }, []);
  async function run(action: () => Promise<void>) {
    setBusy(true); setError('');
    try { await action(); } catch (e) { setError(String(e)); } finally { setBusy(false); }
  }
  const profile = { targetHz: target, ssbPilot: pilot, preset };
  const bins = state.spectrum?.relativeDb ?? [];
  const points = bins.map((v, i) => (i * 480 / Math.max(1, bins.length - 1)) + ',' + (100 - Math.max(0, Math.min(80, Number.isFinite(v) ? v : 0)))).join(' ');
  return <section className="panel">
    <header>STATION AFC</header>
    <p>Tracking job: {job.running ? job.jobId : 'not running'}</p>
    <label>MODE <select value={mode} onChange={e => setMode(e.target.value)}><option>FM</option><option>CW</option><option>SSB</option></select></label>
    <label>CONTROL <select value={control} onChange={e => setControl(e.target.value)}><option>Assist</option><option>Auto</option></select></label>
    <label>POLARITY <select value={sign} onChange={e => setSign(Number(e.target.value))}><option value={0}>Auto</option><option value={1}>+</option><option value={-1}>−</option></select></label>
    <label>ACQUISITION <select value={preset} onChange={e => setPreset(e.target.value)}>{['Adaptive','Fast','Balanced','Sensitive'].map(p => <option key={p}>{p}</option>)}</select></label>
    <label>TARGET Hz <input type="number" value={target} onChange={e => setTarget(Number(e.target.value))} /></label>
    <label>MAX CORRECTION Hz <input type="number" min="1" value={max} onChange={e => setMax(Number(e.target.value))} /></label>
    <label><input type="checkbox" checked={pilot} onChange={e => setPilot(e.target.checked)} /> SSB pilot</label>
    <label><input type="checkbox" checked={calibrate} onChange={e => setCalibrate(e.target.checked)} /> Calibrate polarity</label>
    <button disabled={busy || !job.running || Boolean(state.running)} onClick={() => void run(async () => setState(await stationApi<Afc>('afc/start', { target: profile, control: { jobId: job.jobId, mode, control, sign, maxCorrectionHz: max, fmDeadbandHz: 20, toneDeadbandHz: 5, gentleRelease: true, autoCalibrate: calibrate } })))}>START AFC</button>
    <button disabled={busy || !state.running} onClick={() => void run(async () => setState(await stationApi<Afc>('afc/retarget', profile)))}>RETARGET</button>
    <button disabled={busy || !state.running} onClick={() => void run(async () => setState(await stationApi<Afc>('afc/stop', {})))}>STOP AFC</button>
    <p>{state.afc?.state ?? 'Off'} · observed {(state.afc?.observedHz ?? 0).toFixed(1)} Hz · correction {(state.afc?.correctionHz ?? 0).toFixed(1)} Hz · confidence {(state.afc?.confidence ?? 0).toFixed(2)}</p>
    <p>{state.detail} {state.afc?.calibrationState}</p>
    {bins.length > 1 && <svg viewBox="0 0 480 120" width="100%" aria-label="Station AFC relative IF spectrum"><path d="M0 100H480 M240 0V100" stroke="currentColor" opacity=".4"/><polyline points={points} fill="none" stroke="#66d9ef"/><text x="0" y="115" fill="currentColor" fontSize="11">−6000 Hz</text><text x="240" y="115" fill="currentColor" fontSize="11" textAnchor="middle">0</text><text x="480" y="115" fill="currentColor" fontSize="11" textAnchor="end">6000 Hz</text></svg>}
    <button disabled={busy} onClick={() => void run(async () => setEndpoints(await stationApi<Endpoints>('afc/endpoints')))}>LIST STATION IF ENDPOINTS</button>
    {(endpoints.endpoints ?? []).map(ep => <p key={ep.id}>{ep.name} · {ep.sampleRate ?? 0} Hz · {ep.detail}</p>)}
    {error && <p role="alert">{error}</p>}
  </section>;
}
