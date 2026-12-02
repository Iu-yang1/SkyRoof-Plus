import { useEffect, useState } from 'react';
import { stationApi } from './stationApi';

type Recording = { running?: boolean; id?: string; samples?: string; durationSeconds?: number; discontinuities?: number; detail?: string };
type FileEntry = { name: string; sizeBytes: string; finalized?: boolean; detail?: string; modifiedUtcMs: string };
type FilePage = { files?: FileEntry[]; nextBeforeName?: string };

export function RecorderPanel() {
  const [kind, setKind] = useState(1);
  const [resume, setResume] = useState(false);
  const [recording, setRecording] = useState<Recording>({});
  const [files, setFiles] = useState<FileEntry[]>([]);
  const [cursor, setCursor] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    let closed = false;
    let pending = false;
    async function poll() {
      if (pending || closed) return;
      pending = true;
      try {
        const result = await stationApi<Recording>('recording/status');
        if (!closed) setRecording(result);
      } catch (e) { if (!closed) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 1500);
    return () => { closed = true; window.clearInterval(timer); };
  }, []);
  async function list(next = false) {
    const page = await stationApi<FilePage>('recording/list', { limit: 100, beforeName: next ? cursor : '' });
    setFiles(page.files ?? []);
    setCursor(page.nextBeforeName ?? '');
  }
  async function run(action: () => Promise<void>) {
    setBusy(true); setError('');
    try { await action(); } catch (e) { setError(String(e)); } finally { setBusy(false); }
  }
  return <section className="panel">
    <header>STATION RECORDER</header>
    <label>INPUT <select value={kind} onChange={e => setKind(Number(e.target.value))}>
      <option value={1}>RX AF PCM</option><option value={9}>Processed IQ CF32</option><option value={10}>Raw IQ CF32</option>
    </select></label>
    <label><input type="checkbox" checked={resume} onChange={e => setResume(e.target.checked)} /> Resume after restart</label>
    <button disabled={busy || Boolean(recording.running)} onClick={() => void run(async () => setRecording(await stationApi<Recording>('recording/start', { kind, resumeAfterRestart: resume })))}>START</button>
    <button disabled={busy || !recording.running} onClick={() => void run(async () => { setRecording(await stationApi<Recording>('recording/stop', { expectedId: recording.id })); await list(); })}>STOP</button>
    <p>{recording.running ? 'RECORDING' : 'IDLE'} · {(recording.durationSeconds ?? 0).toFixed(1)} s · {recording.samples ?? '0'} samples · {recording.discontinuities ?? 0} gaps</p>
    <small>{recording.detail}</small>
    <p><button disabled={busy} onClick={() => void run(() => list())}>REFRESH FILES</button> <button disabled={busy || !cursor} onClick={() => void run(() => list(true))}>NEXT PAGE</button></p>
    <table><thead><tr><th>Recording</th><th>Bytes</th><th>Action</th></tr></thead><tbody>
      {files.map(file => <tr key={file.name}><td>{file.name}<br />{file.detail}</td><td>{file.sizeBytes}</td><td>
        {file.finalized && <a href={'/api/v1/station/recording/download?name=' + encodeURIComponent(file.name)}>Download</a>}
        <button disabled={busy} onClick={() => { if (window.confirm('Delete ' + file.name + '?')) void run(async () => { await stationApi('recording/delete', { name: file.name }); await list(); }); }}>DELETE</button>
      </td></tr>)}
    </tbody></table>
    {error && <p role="alert">{error}</p>}
  </section>;
}
