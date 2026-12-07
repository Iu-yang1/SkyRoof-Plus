import { useContext, useEffect, useRef, useState } from 'react';
import { DeviceHubContext, WorkspaceActiveContext } from './host';
import { inspectWav, wavSlot } from './wavSlot';
import { SstvImageEncoder } from './SstvImageEncoder';
import { SstvReceiveWorkspace } from './SstvReceiveWorkspace';
import { createSstvTuneWav } from './sstvTuneWav';
import type { SstvMode } from './SstvImageCanvas';
import { formatSstvProgress, type SstvProgress } from './sstvProgress';

export function SstvPanel() {
  const hub = useContext(DeviceHubContext);
  const active = useContext(WorkspaceActiveContext);
  const [file, setFile] = useState<File | null>(null);
  const [raster, setRaster] = useState<{ mode: SstvMode; clockPpm: number } | null>(null);
  const [progress, setProgress] = useState('');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const [rxMode, setRxMode] = useState('');
  const [tuneHz, setTuneHz] = useState(1750);
  const [tuneSeconds, setTuneSeconds] = useState(1);
  const cancellation = useRef<AbortController | null>(null);
  useEffect(() => () => cancellation.current?.abort(), []);
  useEffect(() => { if (!active || !hub) cancellation.current?.abort(); }, [active, hub]);

  async function transmit(waveform: File | null = file) {
    if (!waveform || !active || !hub || cancellation.current) return;
    const controller = new AbortController();
    cancellation.current = controller;
    setBusy(true); setProgress('');
    let poll: number | undefined;
    let polling = false;
    try {
      const wav = await inspectWav(waveform);
      const samples = wav.dataBytes / wav.blockAlign;
      if (wav.channels !== 1 || !Number.isInteger(samples) || samples < 1 || samples > 540 * 48000)
        throw new Error('Select mono 48 kHz PCM16 SSTV WAV (maximum 540 seconds).');
      const pcm = await wavSlot(waveform, wav, 0, 0, samples);
      setStatus('Uploading sealed waveform; Station will use current TX CAT readback.');
      const jobId = crypto.randomUUID();
      const metadata = waveform === file ? raster : null;
      poll = window.setInterval(async () => {
        if (polling || controller.signal.aborted) return;
        polling = true;
        try {
          const reply = await fetch('/api/v1/dsp/sstv/progress/' + jobId, { signal: controller.signal, cache: 'no-store' });
          if (reply.ok) {
            const detail = formatSstvProgress(await reply.json() as SstvProgress, metadata);
            if (cancellation.current === controller) setProgress(detail);
          }
        } catch { /* Read-only progress must not cancel an active TX. */ }
        finally { polling = false; }
      }, 500);
      const response = await fetch('/api/v1/dsp/sstv/transmit?jobId=' + jobId, {
        method: 'POST', headers: { 'Content-Type': 'application/octet-stream' },
        body: pcm, signal: controller.signal
      });
      if (!response.ok) throw new Error(await response.text());
      const receipt = await response.json();
      setStatus('Station receipt: ' + receipt.state + ' · ' + receipt.sourceSamples + ' samples');
    } catch (error) {
      setStatus(controller.signal.aborted ? 'Cancellation requested; verify CAT RX readback.' : String(error));
    } finally { window.clearInterval(poll); cancellation.current = null; controller.abort(); setBusy(false); setProgress(''); }
  }

  return <section className="panel">
    <header>SSTV · STATION RX / TX</header>
    <SstvReceiveWorkspace available={!!hub && active} onMode={setRxMode} />
    <SstvImageEncoder available={!!hub && active} txBusy={busy} onEncoded={(encoded, metadata) => { setFile(encoded); setRaster(metadata); }} receivedMode={rxMode} />
    <label>Encoded SSTV WAV<input type="file" accept=".wav,audio/wav" disabled={busy}
      onChange={event => { setFile(event.target.files?.[0] ?? null); setRaster(null); }} /></label>
    <p>Selected TX waveform: {file?.name ?? 'None'}</p>
    <div className="audio-buttons">
      <button type="button" disabled={!file || !active || !hub || busy} onClick={() => void transmit()}>TRANSMIT WAV</button>
      <button type="button" disabled={!busy} onClick={() => cancellation.current?.abort()}>CANCEL TX</button>
    </div>
    <fieldset disabled={!hub || !active || busy}>
      <legend>TX tune tone</legend>
      <label>Tune frequency Hz<input type="number" min={300} max={3000} value={tuneHz} onChange={e => setTuneHz(Number(e.target.value))} /></label>
      <label>Tune duration seconds<input type="number" min={1} max={540} value={tuneSeconds} onChange={e => setTuneSeconds(Number(e.target.value))} /></label>
      <button type="button" disabled={!Number.isFinite(tuneHz) || tuneHz < 300 || tuneHz > 3000 || !Number.isFinite(tuneSeconds) || tuneSeconds < 1 || tuneSeconds > 540}
        onClick={() => void transmit(createSstvTuneWav(tuneHz, tuneSeconds))}>TRANSMIT TUNE</button>
    </fieldset>
    <p>{status}</p>
    {busy && progress && <p role="status">{progress}</p>}
    <small>TX uses the Station Device transaction. RX uses the shared Station telemetry receiver; starting SSTV replaces its current profile. AF correction does not change CAT.</small>
  </section>;
}
