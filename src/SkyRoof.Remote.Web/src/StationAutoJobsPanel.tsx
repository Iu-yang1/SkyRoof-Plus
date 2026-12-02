import { useEffect, useState } from 'react';
import { autoJobRequest, type StationAutoJob, type StationAutoPage } from './stationAutoJobs';
import type { Ft4AutoEvent } from './Ft4AutoEvents';

export function StationAutoJobsPanel({ available }: { available: boolean }) {
  const [draft, setDraft] = useState('');
  const [selected, setSelected] = useState('');
  const [job, setJob] = useState<StationAutoJob | null>(null);
  const [events, setEvents] = useState<{ sequence: number; event: Ft4AutoEvent }[]>([]);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!selected || !available) return;
    const abort = new AbortController();
    let after = 0;
    let timer: number | undefined;
    setJob(null);
    setEvents([]);
    async function poll() {
      try {
        const page = await autoJobRequest<StationAutoPage>('/' + encodeURIComponent(selected) + '/events?after=' + after,
          { signal: abort.signal });
        if (abort.signal.aborted) return;
        const rows = page.events.map(item => ({ sequence: item.sequence, event: JSON.parse(item.json) as Ft4AutoEvent }));
        after = rows.at(-1)?.sequence ?? after;
        setEvents(previous => [...previous, ...rows].slice(-100));
        setJob(page.status);
        setError('');
        if (!page.status.running && after >= page.status.lastSequence) return;
      } catch (err) {
        if (abort.signal.aborted) return;
        setError(String(err));
      }
      if (!abort.signal.aborted) timer = window.setTimeout(() => void poll(), 1000);
    }
    void poll();
    return () => { abort.abort(); window.clearTimeout(timer); };
  }, [available, selected]);

  async function findActive() {
    setBusy(true);
    try {
      const { job: active } = await autoJobRequest<{ job: StationAutoJob | null }>('/active');
      if (!active) { setSelected(''); setError('No active detached job for this account.'); return; }
      setDraft(active.jobId);
      setSelected(active.jobId);
      setError('');
    } catch (err) { setError(String(err)); }
    finally { setBusy(false); }
  }

  async function stop() {
    setBusy(true);
    try {
      const stopped = await autoJobRequest<StationAutoJob>('/' + encodeURIComponent(selected) + '/stop', { method: 'POST' });
      setJob(stopped);
      setError('');
    } catch (err) { setError(String(err)); }
    finally { setBusy(false); }
  }

  return <section aria-label="Station detached jobs">
    <header>STATION JOBS · DETACHED</header>
    <label>Station job ID <input value={draft} onChange={e => setDraft(e.target.value)} /></label>
    <button disabled={!available || busy} onClick={() => void findActive()}>FIND ACTIVE JOB</button>
    <button disabled={!available || busy || !draft.trim()} onClick={() => { setSelected(draft.trim()); setError(''); }}>RECONNECT JOB</button>
    <button disabled={!available || busy || !selected} onClick={() => void stop()}>STOP STATION JOB</button>
    {job && <p role="status">{job.mode} · {job.state} · {job.jobId}</p>}
    {error && <p role="alert">{error}</p>}
    <div>{events.map(({ sequence, event }) => <div key={sequence}>{sequence} · {event.state} {event.stage} {event.message} {event.error}</div>)}</div>
  </section>;
}
