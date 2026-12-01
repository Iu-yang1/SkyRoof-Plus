import { useEffect, useState } from 'react';
import type { PassWindow, SkyPoint } from './OrbitAnalysisView';
import { stationApi } from './stationApi';
import { TargetGroupsPanel } from './TargetGroupsPanel';

export type PlannedPasses = { tracking: object; label: string; passes: PassWindow[] };
export type Entry = { id: string; label: string; startUtcMs: string; endUtcMs: string; priority: number; recordAudio: boolean; recordIq?: boolean; tracking: object; skyPath?: SkyPoint[]; culminationUtcMs?: string; maximumElevationDegrees?: number };
type Status = { id?: string; running?: boolean; phase?: string; detail?: string; activePassId?: string; preselectedPassId?: string; prepositionedPassId?: string; passes?: Entry[] };
const utc = (ms: string) => new Date(Number(ms)).toISOString().slice(0, 19).replace('T', ' ');

export function PassSchedulePanel({ available, planned }: { available: boolean; planned: PlannedPasses | null }) {
  const [entries, setEntries] = useState<Entry[]>([]);
  const [priority, setPriority] = useState(0);
  const [record, setRecord] = useState('off');
  const [policy, setPolicy] = useState('finish');
  const [hysteresis, setHysteresis] = useState(2);
  const [preselect, setPreselect] = useState(false);
  const [preposition, setPreposition] = useState(false);
  const [resume, setResume] = useState(false);
  const [status, setStatus] = useState<Status>({});
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (!available) return;
    let disposed = false, pending = false;
    async function poll() {
      if (disposed || pending) return;
      pending = true;
      try {
        const value = await stationApi<Status>('schedule');
        if (!disposed) setStatus(value);
      } catch (e) { if (!disposed) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 2500);
    return () => { disposed = true; window.clearInterval(timer); };
  }, [available]);
  function queue(pass: PassWindow) {
    if (!planned) return;
    const id = Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2, '0')).join('');
    setEntries(old => [...old, { id, label: planned.label, tracking: planned.tracking,
      startUtcMs: pass.aosUtcMilliseconds, endUtcMs: pass.losUtcMilliseconds, priority, recordAudio: record === 'af', recordIq: record === 'iq', skyPath: pass.skyPath, culminationUtcMs: pass.culminationUtcMilliseconds, maximumElevationDegrees: pass.maximumElevationDegrees }]);
  }
  async function command(start: boolean) {
    setBusy(true); setError('');
    try {
      setStatus(await stationApi<Status>('schedule/' + (start ? 'start' : 'stop'),
        start ? { passes: entries, finishCurrent: policy === 'finish', highestElevation: policy === 'elevation', elevationHysteresisDegrees: hysteresis, resumeAfterRestart: resume, preselectRadio: preselect, prepositionRotator: preposition } : { jobId: status.id }));
    } catch (e) { setError(String(e)); }
    finally { setBusy(false); }
  }
  return <section aria-label="Station pass schedule">
    <h4>MULTI-TARGET PASS SCHEDULE · UTC</h4>
    <label>Priority <input type="number" value={priority} onChange={e => setPriority(Number(e.target.value))}/></label>
    <label>Recording <select value={record} onChange={e => setRecord(e.target.value)}><option value="off">Off</option><option value="af">AF</option><option value="iq">IQ</option></select></label>
    <label>Overlap <select value={policy} onChange={e => setPolicy(e.target.value)}>
      <option value="finish">Finish current pass</option><option value="priority">Priority</option>
      <option value="elevation">Highest elevation</option></select></label>
    <label>Hysteresis ° <input type="number" min="0" step="0.1" value={hysteresis} onChange={e => setHysteresis(Number(e.target.value))}/></label>
    <label><input type="checkbox" checked={resume} onChange={e => setResume(e.target.checked)}/>Resume after Station restart</label>
    <label><input type="checkbox" checked={preselect} onChange={e => setPreselect(e.target.checked)}/>Preselect radio</label>
    <label><input type="checkbox" checked={preposition} onChange={e => setPreposition(e.target.checked)}/>Preposition 60 s</label>
    {planned?.passes.map(p => <div key={p.aosUtcMilliseconds}>
      {planned.label} · {utc(p.aosUtcMilliseconds)} – {utc(p.losUtcMilliseconds)}
      <button onClick={() => queue(p)}>QUEUE PASS</button>
    </div>)}
    <TargetGroupsPanel available={available} planned={planned} priority={priority} record={record === 'af'} recordIq={record === 'iq'} onPlan={passes => setEntries(old => [...old, ...passes])} />
    <h5>Draft timeline</h5>
    <ScheduleGraph entries={entries} />
    {entries.slice().sort((a,b) => Number(a.startUtcMs)-Number(b.startUtcMs)).map(e => <div key={e.id}>
      {e.label} · {utc(e.startUtcMs)} – {utc(e.endUtcMs)} · priority {e.priority} {e.recordIq ? '· IQ REC' : e.recordAudio ? '· AF REC' : ''}
      <button onClick={() => setEntries(old => old.filter(p => p.id !== e.id))}>REMOVE</button>
    </div>)}
    <button disabled={!available || busy || !entries.length} onClick={() => void command(true)}>START SCHEDULE</button>
    <button disabled={!available || busy || !status.running} onClick={() => void command(false)}>STOP SCHEDULE</button>
    <p role="status">{status.phase ?? 'idle'} · {status.detail}</p>
    <ScheduleGraph entries={status.passes ?? []} status={status} />
    {(status.passes ?? []).map(e => <div key={e.id}>{e.id === status.activePassId ? 'ACTIVE · ' : ''}{e.label} · {utc(e.startUtcMs)} – {utc(e.endUtcMs)}</div>)}
    {error && <p role="alert">{error}</p>}
    <small>Runs in Station after client disconnect. Optional restart recovery recomputes current UTC, never replays expired passes.</small>
  </section>;
}

function ScheduleGraph({ entries, status }: { entries: Entry[]; status?: Status }) {
  if (!entries.length) return null;
  const start = Math.min(...entries.map(p => Number(p.startUtcMs)));
  const end = Math.max(...entries.map(p => Number(p.endUtcMs)));
  const span = Math.max(1, end - start);
  const x = (ms: string) => 45 + (Number(ms) - start) / span * 655;
  const y = (el: number) => 155 - Math.max(0, Math.min(90, el)) / 90 * 135;
  return <svg viewBox="0 0 725 190" width="100%" aria-label="UTC schedule elevation timeline">
    {[0,30,60,90].map(el => <g key={el}><line x1="45" x2="700" y1={y(el)} y2={y(el)} stroke="currentColor" opacity=".2"/>
      <text x="4" y={y(el)+4} fontSize="11" fill="currentColor">{el}°</text></g>)}
    {[0,.5,1].map(f => <text key={f} x={45+655*f} y="175" textAnchor={f === 0 ? 'start' : f === 1 ? 'end' : 'middle'} fontSize="10" fill="currentColor">{utc(String(start+span*f))}</text>)}
    {entries.map(p => {
      const color = p.id === status?.activePassId ? '#6bdd83' : p.id === status?.prepositionedPassId ? '#ffb65c' : p.id === status?.preselectedPassId ? '#ffd166' : '#66d9ef';
      const points = (p.skyPath ?? []).filter(q => Number.isFinite(q.elevationDegrees ?? 0));
      return <g key={p.id}><title>{p.label} · {utc(p.startUtcMs)} – {utc(p.endUtcMs)}</title>
        {points.length > 1 ? <polyline points={points.map(q => x(q.utcMilliseconds)+','+y(q.elevationDegrees ?? 0)).join(' ')} stroke={color} strokeWidth="2" fill="none"/> :
          <line x1={x(p.startUtcMs)} x2={x(p.endUtcMs)} y1="151" y2="151" stroke={color} strokeDasharray="3 3"/>}
      </g>;
    })}
  </svg>;
}
