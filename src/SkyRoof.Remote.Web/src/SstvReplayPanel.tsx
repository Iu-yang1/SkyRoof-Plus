import { useEffect, useRef, useState } from 'react';
import type { TelemetryConfig } from './TelemetryProfiles';

export function SstvReplayPanel({ available, config }: { available: boolean; config: TelemetryConfig }) {
  const [wav, setWav] = useState<File | null>(null);
  const [phase, setPhase] = useState(0);
  const [headerless, setHeaderless] = useState(false);
  const [url, setUrl] = useState('');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);
  useEffect(() => { if (!available) pending.current?.abort(); }, [available]);
  useEffect(() => () => { if (url) URL.revokeObjectURL(url); }, [url]);
  async function replay() {
    if (!wav || pending.current || !available) return;
    const controller = new AbortController();
    pending.current = controller; setBusy(true); setStatus('Redrawing on Station DSP');
    try {
      const query = new URLSearchParams({ mode: config.sstvManualMode ?? '', afShiftHz: String(config.sstvAfShiftHz ?? 0),
        autoAfc: String(config.sstvAfc ?? true), clockPpm: String(config.sstvClockPpm ?? 0),
        phaseMs: String(phase), headerless: String(headerless), filterPreset: String(config.sstvFilterPreset ?? 0),
        blackOffsetHz: String(config.sstvBlackOffsetHz ?? 0), whiteOffsetHz: String(config.sstvWhiteOffsetHz ?? 0) });
      const response = await fetch('/api/v1/dsp/sstv/replay?' + query, {
        method: 'POST', headers: { 'Content-Type': 'audio/wav' }, body: wav, signal: controller.signal
      });
      if (!response.ok) throw new Error(await response.text());
      setUrl(URL.createObjectURL(await response.blob())); setStatus('Redraw complete (offline, no radio TX)');
    } catch (e) { setStatus(controller.signal.aborted ? 'Redraw cancelled' : String(e)); }
    finally { pending.current = null; setBusy(false); }
  }
  return <details><summary>RX BUFFER REDRAW</summary>
    <fieldset disabled={!available || busy}>
      <label>RX recording WAV<input type="file" accept=".wav,audio/wav" onChange={e => setWav(e.target.files?.[0] ?? null)} /></label>
      <label>RX phase ms<input type="number" step=".1" min={-2000} max={2000} value={phase} onChange={e => setPhase(Number(e.target.value))} /></label>
      <label><input type="checkbox" checked={headerless} onChange={e => setHeaderless(e.target.checked)} />Headerless raster (select RX mode above)</label>
      <button type="button" disabled={!wav || (headerless && !config.sstvManualMode)} onClick={() => void replay()}>REDRAW WAV</button>
    </fieldset>
    <button type="button" disabled={!busy} onClick={() => pending.current?.abort()}>CANCEL REDRAW</button>
    <p role="status">{status}</p>
    {url && <><img src={url} alt="Redrawn SSTV" style={{width:'100%',objectFit:'contain'}} /><a href={url} download="sstv-redrawn.png">DOWNLOAD PNG</a></>}
  </details>;
}
