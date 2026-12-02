import { useEffect, useRef, useState } from 'react';
import { NativeAutoPanel } from './NativeAutoPanel';

type Decode = { text: string; frequencyHz: number; snrDb: number };
type Batch = { state: string; mode?: string; utc?: string; messages?: Decode[]; error?: string };
export function NativeDigitalPanel({ available }: { available: boolean }) {
  const [mode, setMode] = useState('FT8');
  const [period, setPeriod] = useState(15);
  const [message, setMessage] = useState('');
  const [frequency, setFrequency] = useState('');
  const [audio, setAudio] = useState(1500);
  const [gain, setGain] = useState(0.5);
  const [odd, setOdd] = useState(false);
  const [status, setStatus] = useState('');
  const [batches, setBatches] = useState<Batch[]>([]);
  const [running, setRunning] = useState(false);
  const [autoRunning, setAutoRunning] = useState(false);
  const tx = useRef<AbortController | null>(null);
  useEffect(() => () => tx.current?.abort(), []);
  useEffect(() => {
    if (!available) return;
    let stopped = false, pending = false;
    async function read() {
      if (pending || stopped) return;
      pending = true;
      try {
        const response = await fetch('/api/v1/dsp/native', { credentials: 'include' });
        if (!response.ok) throw new Error('Native DSP HTTP ' + response.status);
        const data = await response.json() as { results: Batch[] };
        if (!stopped) setBatches(data.results);
      } catch (error) { if (!stopped) setStatus(String(error)); }
      finally { pending = false; }
    }
    void read();
    const timer = window.setInterval(() => void read(), 1000);
    return () => { stopped = true; window.clearInterval(timer); tx.current?.abort(); };
  }, [available]);

  async function send(path: string, method: string, body: object, signal?: AbortSignal) {
    const response = await fetch('/api/v1/dsp/native' + path, { method, credentials: 'include',
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal });
    if (!response.ok) throw new Error(await response.text() || 'HTTP ' + response.status);
    return await response.json();
  }
  async function configure(enabled: boolean) {
    try {
      await send('', 'PUT', { enabled, mode, periodSeconds: mode === 'MSK144' ? period : 0, rxHz: audio, toleranceHz: 100 });
      setStatus(enabled ? mode + ' RX configured' : 'Native RX stopped');
    } catch (error) { setStatus(String(error)); }
  }
  async function transmit() {
    if (tx.current) return;
    const controller = new AbortController();
    tx.current = controller;
    setRunning(true);
    try {
      const result = await send('/transmit', 'POST', { mode, message, frequencyHz: Math.round(Number(frequency) * 1e6),
        audioHz: audio, gain, odd, periodSeconds: mode === 'MSK144' ? period : 0 }, controller.signal);
      setStatus(result.state);
    } catch (error) { setStatus(String(error)); }
    finally { tx.current = null; setRunning(false); }
  }
  return <section>
    <header>FT8 / MSK144 / WSPR · Native DSP</header>
    <label>Mode <select value={mode} onChange={e => setMode(e.target.value)}><option>FT8</option><option>MSK144</option><option>WSPR</option></select></label>
    {mode === 'MSK144' && <label>Period <select value={period} onChange={e => setPeriod(Number(e.target.value))}>{[5,10,15,30].map(n => <option key={n}>{n}</option>)}</select></label>}
    <label>{mode === 'MSK144' ? 'RX center / TX AF Hz (TX fixed 1500)' : 'TX AF Hz'} <input type="number" value={audio} onChange={e => setAudio(Number(e.target.value))} /></label>
    <button disabled={!available || autoRunning} onClick={() => void configure(true)}>START NATIVE RX</button>
    <button disabled={!available} onClick={() => void configure(false)}>STOP NATIVE RX</button>
    <label>TX MHz <input value={frequency} onChange={e => setFrequency(e.target.value)} /></label>
    <label>Message <input value={message} onChange={e => setMessage(e.target.value)} /></label>
    <label>Gain <input type="number" min="0" max="1" step="0.05" value={gain} onChange={e => setGain(Number(e.target.value))} /></label>
    <label><input type="checkbox" checked={odd} onChange={e => setOdd(e.target.checked)} />Odd period</label>
    <button disabled={!available || running || autoRunning} onClick={() => void transmit()}>TIMED NATIVE TX</button>
    <button disabled={!running} onClick={() => tx.current?.abort()}>CANCEL TX</button>
    <NativeAutoPanel available={available && !running} mode={mode} period={period} frequencyHz={Math.round(Number(frequency) * 1e6)}
      audioHz={audio} gain={gain} odd={odd} message={message} onRunning={setAutoRunning} />
    <p role="status">{status}</p>
    {batches.slice().reverse().map((batch, i) => <div key={i}>{batch.utc} {batch.mode} {batch.state} {batch.error}
      {batch.messages?.map((row, j) => <div key={j}>{row.snrDb} dB · {row.frequencyHz.toFixed(1)} Hz · {row.text}</div>)}</div>)}
  </section>;
}
