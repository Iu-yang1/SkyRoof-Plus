import type { SstvMode } from './SstvImageCanvas';

export type SstvProgress = { state: string; playbackBackend: string; sourceSamples: number; processedSourceSamples: number };
export function formatSstvProgress(progress: SstvProgress, raster: { mode: SstvMode; clockPpm: number } | null) {
  if (progress.state === 'preparing') return 'Station preparing sealed waveform';
  const seconds = progress.processedSourceSamples / 48000;
  const total = progress.sourceSamples / 48000;
  const source = progress.playbackBackend === 'station-wasapi' ? 'rendered AF' : 'submitted LAN AF';
  const text = `Station ${seconds.toFixed(1)}/${total.toFixed(1)} s · ${source}`;
  if (!raster) return text;
  const { mode, clockPpm } = raster;
  if (mode.headerMs === undefined || !mode.lineMs || !mode.lines) return text;
  const scans = Math.max(0, Math.min(mode.lines, Math.floor((seconds * 1000 / (1 + clockPpm / 1e6) - mode.headerMs) / mode.lineMs + 1e-9)));
  return `${text} · ${Math.floor(scans * mode.height / mode.lines)}/${mode.height} rows`;
}
