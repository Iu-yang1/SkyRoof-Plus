import { useEffect, useRef } from 'react';
import type { ReplaySpectrum, ReplayKnot } from './offlineReplayApi';

export function ReplayWaterfall({ spectrum, offset, track, onTune }: {
  spectrum: ReplaySpectrum; offset: number; track: ReplayKnot[]; onTune: (hz: number) => void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const rows = spectrum.rows ?? [];
  useEffect(() => {
    const target = canvas.current;
    if (!target || !rows.length) return;
    const context = target.getContext('2d');
    if (!context) return;
    const width = spectrum.fftSize, height = rows.length;
    const image = context.createImageData(width, height);
    rows.forEach((row, y) => row.dbfs.forEach((db, x) => {
      const v = Math.max(0, Math.min(1, (db + 110) / 100));
      const at = 4 * (y * width + x);
      image.data[at] = Math.round(255 * Math.max(0, (v - .55) / .45));
      image.data[at + 1] = Math.round(255 * Math.max(0, (v - .25) / .75));
      image.data[at + 2] = Math.round(255 * Math.min(1, v * 2));
      image.data[at + 3] = 255;
    }));
    context.putImageData(image, 0, 0);
    context.strokeStyle = '#ffce54';
    context.beginPath();
    const first = Number(rows[0].firstSample ?? 0), last = Number(rows[height - 1].endSample);
    if (track.length > 0) {
      const points = track.filter(p => p.sampleIndex >= first && p.sampleIndex <= last);
      points.forEach((point, i) => {
        const x = (0.5 + (point.offsetHz + offset) / spectrum.sampleRate) * width;
        const y = (point.sampleIndex - first) / (last - first) * height;
        if (i === 0) context.moveTo(x, y); else context.lineTo(x, y);
      });
    } else {
      const x = (0.5 + offset / spectrum.sampleRate) * width;
      context.moveTo(x, 0); context.lineTo(x, height);
    }
    context.stroke();
  }, [spectrum, rows, offset, track]);
  if (!rows.length) return null;
  return <div>
    <canvas ref={canvas} width={spectrum.fftSize} height={rows.length}
      style={{ width: '100%', height: 220, imageRendering: 'pixelated', cursor: 'crosshair' }}
      aria-label="Recording waterfall"
      onClick={event => {
        const bounds = event.currentTarget.getBoundingClientRect();
        onTune(Math.round(((event.clientX - bounds.left) / bounds.width - .5) * spectrum.sampleRate));
      }} />
    <small>−{spectrum.sampleRate / 2} Hz · 0 · +{spectrum.sampleRate / 2} Hz | dBFS −110…−10</small>
  </div>;
}
