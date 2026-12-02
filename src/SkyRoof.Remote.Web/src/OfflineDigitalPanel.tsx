import { useEffect, useRef, useState } from 'react';
import type { Config } from './Q65ReceivePanel';
import { inspectWav, wavSlot } from './wavSlot';

type DecodeRow = { text?: string; frequencyHz?: number; snrDb?: number; dtSeconds?: number };
type Result = { messages?: string[]; rows?: DecodeRow[]; periodIndex?: string };

function lines(result: Result) {
  return [...(result.messages ?? []), ...(result.rows ?? []).map(row =>
    (row.snrDb ?? 0).toFixed(1) + ' dB · ' + (row.frequencyHz ?? 0).toFixed(1) + ' Hz · ' + (row.text ?? ''))];
}

export function OfflineDigitalPanel({ available, q65 }: { available: boolean; q65: Config }) {
  const [file, setFile] = useState<File | null>(null);
  const [mode, setMode] = useState('FT4');
  const [offset, setOffset] = useState(0);
  const [right, setRight] = useState(false);
  const [count, setCount] = useState(2);
  const [same, setSame] = useState(true);
  const [status, setStatus] = useState('');
  const [results, setResults] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  async function decode(series: boolean) {
    if (!file || pending.current) return;
    const abort = new AbortController();
    pending.current = abort;
    setBusy(true);
    setResults([]);
    try {
      const seconds = Number(q65.submode.slice(0, -1)), stride = same ? 2 : 1;
      const samples = mode === 'Q65' || series ? seconds * 48000 : mode === 'FT4' ? 290304 :
        mode === 'WSPR' ? 5760000 : 720000;
      const cycles = series ? count : 1;
      if (!Number.isInteger(cycles) || cycles < 1) throw new Error('Enter a positive cycle count');
      const wav = await inspectWav(file);
      const parts: Blob[] = [];
      for (let i = 0; i < cycles; i++) {
        abort.signal.throwIfAborted();
        parts.push(await wavSlot(file, wav, offset + (series ? i * seconds * stride : 0), right ? 1 : 0, samples));
      }
      setStatus('Decoding on Station DSP…');
      const path = series ? 'q65-series?count=' + count + '&stride=' + stride : 'slot?mode=' + mode;
      const response = await fetch('/api/v1/dsp/offline/' + path, {
        method: 'POST', credentials: 'include', signal: abort.signal,
        headers: { 'Content-Type': 'application/octet-stream', 'X-SkyRoof-Q65': JSON.stringify(q65) },
        body: new Blob(parts)
      });
      if (!response.ok) throw new Error(await response.text());
      const output = await response.json() as Result | Result[];
      const decoded = Array.isArray(output) ? output.flatMap((item, i) => [
        'Slot ' + (item.periodIndex ?? i * stride) + ' · WAV +' + (offset + i * seconds * stride).toFixed(3) + 's',
        ...lines(item)
      ]) : lines(output);
      setResults(decoded);
      setStatus(decoded.length ? 'Analysis completed' : 'No decoded messages in selected window');
    } catch (error) { setStatus(abort.signal.aborted ? 'Analysis cancelled' : String(error)); }
    finally { pending.current = null; setBusy(false); }
  }
  return <details>
    <summary>OFFLINE DIGITAL WAV ANALYSIS</summary>
    <label>AF WAV <input type="file" accept=".wav" onChange={e => setFile(e.target.files?.[0] ?? null)} /></label>
    <label>Offline mode <select value={mode} onChange={e => setMode(e.target.value)}>{['FT4','Q65','FT8','MSK144','WSPR'].map(m => <option key={m}>{m}</option>)}</select></label>
    <label>WAV start offset (s) <input type="number" min="0" step="0.001" value={offset} onChange={e => setOffset(Number(e.target.value))}/></label>
    <label><input type="checkbox" checked={right} onChange={e => setRight(e.target.checked)}/>Right AF</label>
    <button disabled={!available || busy || !file} onClick={() => void decode(false)}>DECODE AF SLOT</button>
    <label>Q65 cycles <input type="number" min="1" value={count} onChange={e => setCount(Number(e.target.value))}/></label>
    <label><input type="checkbox" checked={same} onChange={e => setSame(e.target.checked)}/>Same parity</label>
    <button disabled={!available || busy || !file} onClick={() => void decode(true)}>DECODE Q65 SERIES</button>
    <button disabled={!busy} onClick={() => pending.current?.abort()}>CANCEL ANALYSIS</button>
    <p role="status">{status}</p><pre>{results.join('\n')}</pre>
    <small>48 kHz PCM16; Q65 uses the receive profile above and an isolated decoder context, never live RX.</small>
  </details>;
}
