import { useEffect, useState } from 'react';
import { telemetryProfiles, type TelemetryConfig } from './TelemetryProfiles';
import { TelemetryMediaPanel, type TelemetryProduct } from './TelemetryMediaPanel';
import type { SstvMode } from './SstvImageCanvas';
import { SstvRxSpectrum } from './SstvRxSpectrum';
import { SstvReplayPanel } from './SstvReplayPanel';
import { SstvRfTunePanel } from './SstvRfTunePanel';
import type { SstvObservation } from './sstvRfTune';

type RxFrame = Partial<TelemetryProduct> & { state: string; config?: TelemetryConfig; mode?: string;
  detail?: string; levels?: number[]; rows?: number; afcHz?: number; generation?: number; observation?: SstvObservation | null;
  sync?: { observations: number; phaseSamples: number; clockPpm: number; rmsSamples: number; locked: boolean } };

const initial: TelemetryConfig = { ...telemetryProfiles['AO-73'], noradId: 0, satellite: '', transmitter: 'SSTV',
  input: 'tone-audio', decodeSstv: true, sstvOnly: true, sstvAfShiftHz: 0, sstvAfc: true,
  sstvClockPpm: 0, sstvManualMode: '', sstvManagedNative: true, sstvAutoResync: true, sstvAutoSlant: true, sstvSaveAudio: true };

export function SstvReceiveWorkspace({ available, onMode }: { available: boolean; onMode: (mode: string) => void }) {
  const [config, setConfig] = useState(initial);
  const [modes, setModes] = useState<SstvMode[]>([]);
  const [frames, setFrames] = useState<RxFrame[]>([]);
  const [running, setRunning] = useState<TelemetryConfig | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open || !available) return;
    const abort = new AbortController();
    let pending = false;
    async function poll() {
      if (pending || abort.signal.aborted) return;
      pending = true;
      try {
        const res = await fetch('/api/v1/dsp/telemetry', { signal: abort.signal });
        if (!res.ok) throw new Error('RX HTTP ' + res.status);
        const data = await res.json() as { results: RxFrame[] };
        if (abort.signal.aborted) return;
        const latest = data.results.slice().reverse().find(f => f.config && ['receiving','disabled','sstv-spectrum','discontinuity','error'].includes(f.state));
        setRunning(latest?.config?.enabled ? latest.config : null);
        const next = data.results.filter(f => f.config?.sstvOnly && (latest?.generation === undefined || f.generation === undefined || f.generation === latest.generation));
        setFrames(next);
        const mode = next.slice().reverse().find(f => f.state === 'sstv-spectrum' && f.mode)?.mode;
        if (mode) onMode(mode);
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 1000);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [available, open, onMode]);
  async function loadModes() {
    try {
      const response = await fetch('/api/v1/dsp/sstv/modes');
      if (!response.ok) throw new Error(await response.text());
      setModes(await response.json() as SstvMode[]);
    } catch (e) { setError(String(e)); }
  }
  async function apply(enabled: boolean) {
    setBusy(true); setError('');
    try {
      const response = await fetch('/api/v1/dsp/telemetry', { method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ...(enabled ? config : running ?? config), enabled }) });
      if (!response.ok) throw new Error(await response.text());
      const applied = await response.json() as TelemetryConfig;
      setConfig(applied); setRunning(applied.enabled ? applied : null);
    } catch (e) { setError(String(e)); }
    finally { setBusy(false); }
  }
  const spectrum = frames.slice().reverse().find(f => f.state === 'sstv-spectrum');
  const state = frames.slice().reverse().find(f => f.state === 'sstv-state');
  const norad = running?.sstvOnly ? running.noradId : config.noradId;
  const products = frames.filter((f): f is RxFrame & TelemetryProduct => f.state === 'media' && !!f.id && !!f.format && f.config?.noradId === norad).reverse();
  const flags: [keyof TelemetryConfig, string][] = [['sstvAfc','AFC'], ['sstvManagedNative','Managed Robot/PD'],
    ['sstvAutoStartSync','Auto start by sync'], ['sstvAutoRestart','Restart on VIS'], ['sstvAutoStop','Auto stop'],
    ['sstvAutoSlant','Auto slant'], ['sstvAutoResync','Auto resync'], ['sstvSaveAudio','Archive raw AF WAV']];
  return <details onToggle={e => setOpen(e.currentTarget.open)}><summary>SSTV RX · SYNC · HISTORY</summary>
    <fieldset disabled={!available || busy}>
      <p>{running ? running.sstvOnly ? 'Station SSTV RX active' : 'Another telemetry profile is active; START replaces it.' : 'Station RX idle'}</p>
      <label>RX satellite / station name<input value={config.satellite} onChange={e => setConfig(c => ({ ...c, satellite: e.target.value }))} /></label>
      <label>RX NORAD (0 terrestrial)<input type="number" min={0} value={config.noradId} onChange={e => setConfig(c => ({ ...c, noradId: Number(e.target.value) }))} /></label>
      <button type="button" onClick={() => void loadModes()}>LOAD RX MODES</button>
      <label>RX mode<select value={config.sstvManualMode ?? ''} onChange={e => setConfig(c => ({ ...c, sstvManualMode: e.target.value }))}>
        <option value="">Automatic</option>{modes.map(m => <option key={m.name}>{m.name}</option>)}</select></label>
      <label>AF shift Hz<input type="number" min={-500} max={500} value={config.sstvAfShiftHz ?? 0} onChange={e => setConfig(c => ({ ...c, sstvAfShiftHz: Number(e.target.value) }))} /></label>
      <label>RX clock ppm<input type="number" min={-1000} max={1000} value={config.sstvClockPpm ?? 0} onChange={e => setConfig(c => ({ ...c, sstvClockPpm: Number(e.target.value) }))} /></label>
      <label>Video filter (next image)<select value={config.sstvFilterPreset ?? 0} onChange={e => setConfig(c => ({ ...c, sstvFilterPreset: Number(e.target.value) }))}>
        <option value={0}>Standard</option><option value={1}>Fast video</option><option value={2}>Low-noise video</option></select></label>
      <label>Black ΔHz<input type="number" min={-100} max={100} value={config.sstvBlackOffsetHz ?? 0} onChange={e => setConfig(c => ({ ...c, sstvBlackOffsetHz: Number(e.target.value) }))} /></label>
      <label>White ΔHz<input type="number" min={-100} max={100} value={config.sstvWhiteOffsetHz ?? 0} onChange={e => setConfig(c => ({ ...c, sstvWhiteOffsetHz: Number(e.target.value) }))} /></label>
      {flags.map(([key, label]) => <label key={key}><input type="checkbox" checked={Boolean(config[key])}
        onChange={e => setConfig(c => ({ ...c, [key]: e.target.checked }))} />{label}</label>)}
      <button type="button" onClick={() => void apply(true)}>START / APPLY SSTV RX</button>
      <button type="button" disabled={!running?.sstvOnly} onClick={() => void apply(false)}>STOP SSTV RX</button>
    </fieldset>
    <SstvRfTunePanel available={available && open && !!running?.sstvOnly} observation={spectrum?.observation} />
    <SstvRxSpectrum levels={spectrum?.levels ?? []} onShift={delta => setConfig(c => ({ ...c, sstvAfShiftHz: Math.max(-500, Math.min(500, (c.sstvAfShiftHz ?? 0) + delta)) }))} />
    <p role="status">{state?.detail ?? 'Waiting for SSTV'} · {spectrum?.mode || 'AUTO'} · {spectrum?.rows ?? 0} rows · AFC {spectrum?.afcHz?.toFixed(1) ?? '—'} Hz</p>
    {spectrum?.sync && <p>SYNC {spectrum.sync.observations} · {spectrum.sync.clockPpm.toFixed(1)} ppm · RMS {(spectrum.sync.rmsSamples / 48).toFixed(2)} ms</p>}
    {error && <p role="alert">{error}</p>}
    <TelemetryMediaPanel key={norad} available={available && open} norad={norad} products={products} />
    <SstvReplayPanel available={available && open} config={config} />
  </details>;
}
