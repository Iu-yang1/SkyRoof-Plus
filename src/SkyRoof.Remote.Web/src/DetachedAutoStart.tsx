import { useState } from 'react';
import { autoJobRequest, type StationAutoJob } from './stationAutoJobs';

export function DetachedAutoStart({ available, request }: { available: boolean; request: () => object }) {
  const [expanded, setExpanded] = useState(false);
  const [token, setToken] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');

  async function start() {
    setBusy(true);
    setStatus('');
    const credential = token.trim();
    setToken('');
    try {
      const job = await autoJobRequest<StationAutoJob>('', {
        method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + credential },
        body: JSON.stringify(request())
      });
      setStatus('Station job ' + job.jobId + ' · ' + job.state + ' · use STATION JOBS to reconnect or stop.');
    } catch (error) {
      setStatus(String(error) + ' · Check STATION JOBS before retrying.');
    } finally { setBusy(false); }
  }

  return <div>
    <button type="button" onClick={() => { setExpanded(!expanded); setToken(''); }}>DETACHED OPTIONS</button>
    {expanded && <>
      <p>Runs on the station even after closing this page. Stop explicitly in STATION JOBS.</p>
      <label>Station access token <input type="password" autoComplete="off" value={token} onChange={e => setToken(e.target.value)} /></label>
      <button type="button" disabled={!available || busy || !token.trim()} onClick={() => void start()}>START DETACHED JOB</button>
    </>}
    {status && <p role="status">{status}</p>}
  </div>;
}
