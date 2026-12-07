import { useRef } from 'react';

export function SstvRxSpectrum({ levels, onShift }: { levels: number[]; onShift: (delta: number) => void }) {
  const start = useRef<number | null>(null);
  const width = 480;
  const trace = levels.map((v, i) => (i * width / Math.max(1, levels.length - 1)) + ',' + (76 - 70 * Math.sqrt(Math.max(0, Math.min(1, v))))).join(' ');
  return <svg viewBox="0 0 480 96" width="100%" aria-label="SSTV AF spectrum, drag and apply"
    onPointerDown={e => { start.current = e.clientX; e.currentTarget.setPointerCapture(e.pointerId); }}
    onPointerUp={e => {
      if (start.current !== null) {
        const bounds = e.currentTarget.getBoundingClientRect();
        if (bounds.width > 0) onShift(Math.round((e.clientX - start.current) * 2400 / bounds.width));
      }
      start.current = null;
    }} onPointerCancel={() => { start.current = null; }}>
    <rect width="480" height="80" fill="#141b24" />
    {[1200,1500,1900,2300].map(hz => <g key={hz}><line x1={(hz-600)/5} x2={(hz-600)/5} y1="0" y2="80" stroke="#7f98a9" />
      <text x={(hz-600)/5} y="93" fontSize="11" fill="currentColor" textAnchor="middle">{hz}</text></g>)}
    <polyline points={trace} fill="none" stroke="#50b6df" strokeWidth="1.5" />
  </svg>;
}
