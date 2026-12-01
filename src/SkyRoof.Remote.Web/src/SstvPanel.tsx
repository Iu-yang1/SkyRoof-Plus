import { useContext, useEffect, useRef, useState } from 'react';
import { DeviceHubContext, WorkspaceActiveContext } from './host';
import { inspectWav, wavSlot } from './wavSlot';
import { SstvImageEncoder } from './SstvImageEncoder';

export function SstvPanel() {
  const hub = useContext(DeviceHubContext);
  const active = useContext(WorkspaceActiveContext);
  const [file, setFile] = useState<File | null>(null);
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const cancellation = useRef<AbortController | null>(null);
  useEffect(() => () => cancellation.current?.abort(), []);
  useEffect(() => { if (!active || !hub) cancellation.current?.abort(); }, [active, hub]);

  async function transmit() {
    if (!file || !active || !hub || cancellation.current) return;
    const controller = new AbortController();
    cancellation.current = controller;
    setBusy(true);
    try {
      const wav = await inspectWav(file);
      const samples = wav.dataBytes / wav.blockAlign;
      if (wav.channels !== 1 || !Number.isInteger(samples) || samples < 1 || samples > 540 * 48000)
        throw new Error('Select mono 48 kHz PCM16 SSTV WAV (maximum 540 seconds).');
      const pcm = await wavSlot(file, wav, 0, 0, samples);
      setStatus('Uploading sealed waveform; Station will use current TX CAT readback.');
      const response = await fetch('/api/v1/dsp/sstv/transmit', {
        method: 'POST', headers: { 'Content-Type': 'application/octet-stream' },
        body: pcm, signal: controller.signal
      });
      if (!response.ok) throw new Error(await response.text());
      const receipt = await response.json();
      setStatus('Station receipt: ' + receipt.state + ' · ' + receipt.sourceSamples + ' samples');
    } catch (error) {
      setStatus(controller.signal.aborted ? 'Cancellation requested; verify CAT RX readback.' : String(error));
    } finally { cancellation.current = null; setBusy(false); }
  }

  return <section className="panel">
    <header>SSTV · STATION WAVEFORM TX</header>
    <SstvImageEncoder available={!!hub && active} txBusy={busy} onEncoded={setFile} />
    <label>Encoded SSTV WAV<input type="file" accept=".wav,audio/wav" disabled={busy}
      onChange={event => setFile(event.target.files?.[0] ?? null)} /></label>
    <p>Selected TX waveform: {file?.name ?? 'None'}</p>
    <div className="audio-buttons">
      <button type="button" disabled={!file || !active || !hub || busy} onClick={() => void transmit()}>TRANSMIT WAV</button>
      <button type="button" disabled={!busy} onClick={() => cancellation.current?.abort()}>CANCEL TX</button>
    </div>
    <p>{status}</p>
    <small>Encode a picture above or select an existing 48 kHz mono PCM16 WAV. Receive and decoded images are available in Telemetry. TX uses the Station Device transaction; no browser CAT connection.</small>
  </section>;
}
