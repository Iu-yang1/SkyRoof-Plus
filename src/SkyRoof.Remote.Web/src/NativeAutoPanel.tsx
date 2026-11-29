import { DetachedAutoStart } from './DetachedAutoStart';
import { useEffect, useRef, useState } from 'react';
import { readFt4Events, type Ft4AutoEvent } from './Ft4AutoEvents';

type Props = {
  available: boolean; mode: string; period: number; frequencyHz: number;
  audioHz: number; gain: number; odd: boolean; message: string;
  onRunning: (running: boolean) => void;
};

export function NativeAutoPanel({ available, mode, period, frequencyHz, audioHz, gain, odd, message, onRunning }: Props) {
  const [call, setCall] = useState('');
  const [grid, setGrid] = useState('');
  const [target, setTarget] = useState('');
  const [attempts, setAttempts] = useState(4);
  const [interval, setIntervalSlots] = useState(2);
  const [event, setEvent] = useState<Ft4AutoEvent>({ state: 'idle' });
  const current = useRef<AbortController | null>(null);
  const [running, setRunning] = useState(false);
  useEffect(() => () => current.current?.abort(), []);
  useEffect(() => { if (!available) current.current?.abort(); }, [available, running]);

  async function start() {
    if (current.current || !available) return;
    const abort = new AbortController();
    current.current = abort;
    setRunning(true);
    onRunning(true);
    try {
      const response = await fetch('/api/v1/dsp/native/auto', {
        method: 'POST', credentials: 'include', signal: abort.signal,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ mode, call, grid, target, attempts, frequencyHz, audioHz, gain, odd,
          nativePeriodSeconds: mode === 'MSK144' ? period : mode === 'WSPR' ? 120 : 15,
          nativeToleranceHz: 100, beaconMessage: message, beaconIntervalSlots: interval })
      });
      if (!response.ok || !response.body) throw new Error(await response.text());
      await readFt4Events(response.body, setEvent);
    } catch (error) {
      setEvent({ state: abort.signal.aborted ? 'cancel-requested' : 'error', error: String(error) });
    } finally {
      current.current = null;
      setRunning(false);
      onRunning(false);
    }
  }

  return <form onSubmit={e => { e.preventDefault(); void start(); }}>
    <header>{mode === 'WSPR' ? 'WSPR BEACON SCHEDULE' : mode + ' AUTO QSO'}</header>
    {mode !== 'WSPR' ? <>
      <label>MY CALL <input value={call} onChange={e => setCall(e.target.value.toUpperCase())} /></label>
      <label>MY GRID <input value={grid} onChange={e => setGrid(e.target.value.toUpperCase())} /></label>
      <label>DX (blank = CQ) <input value={target} onChange={e => setTarget(e.target.value.toUpperCase())} /></label>
    </> : <label>Interval (120 s slots) <input type="number" min="1" value={interval} onChange={e => setIntervalSlots(Number(e.target.value))} /></label>}
    <label>{mode === 'WSPR' ? 'Transmissions' : 'Attempts per stage'} <input type="number" min="1" value={attempts} onChange={e => setAttempts(Number(e.target.value))} /></label>
    <button type="submit" disabled={!available || running}>START {mode === 'WSPR' ? 'BEACON' : 'AUTO QSO'}</button>
    <button type="button" disabled={!running} onClick={() => current.current?.abort()}>STOP</button>
    <DetachedAutoStart available={available && !running} request={() => ({
      mode, call, grid, target, attempts, frequencyHz, audioHz, gain, odd,
      nativePeriodSeconds: mode === 'MSK144' ? period : mode === 'WSPR' ? 120 : 15,
      nativeToleranceHz: 100, beaconMessage: message, beaconIntervalSlots: interval
    })} />
    <p role="status">{event.state} {event.stage} {event.peer} {event.message} {event.error}</p>
    {event.slotIndex != null && event.slotSeconds != null && <p>{new Date(event.slotIndex * event.slotSeconds * 1000).toISOString()} UTC</p>}
  </form>;
}
