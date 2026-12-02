import { useContext, useEffect, useState } from 'react';
import { DeviceHubContext } from './host';

type Management = { Firmware: string; IdSuffix: string; AzSpeedRaw: number | null; ElSpeedRaw: number | null;
  Mode: string; Travel: string; Outcome: string; Detail: string; CommandAttempted: boolean;
  AzimuthCorrection: number | null; ElevationCorrection: number | null;
  MotorFeedback: { AzimuthDegrees: number; ElevationDegrees: number } | null };

export function Rc3040sManagementPanel() {
  const hub = useContext(DeviceHubContext);
  const [identity, setIdentity] = useState<Management | null>(null);
  const [reply, setReply] = useState<Management | null>(null);
  const [speed, setSpeed] = useState('1000');
  const [az, setAz] = useState('');
  const [el, setEl] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');
  useEffect(() => { setIdentity(null); setReply(null); setStatus(''); }, [hub]);
  async function manage(operation: string) {
    if (!hub || busy) return;
    setBusy(true);
    try {
      const value = await hub.invoke<Management>('ManageRc3040s', operation, Number(speed),
        identity?.Firmware ?? '', identity?.IdSuffix ?? '', Number(az), Number(el));
      setReply(value);
      if (operation === 'restart') setIdentity(null);
      else if (value.Firmware && value.IdSuffix) setIdentity(value);
      setStatus(value.Outcome + ': ' + value.Detail);
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }
  const validSpeed = Number.isInteger(Number(speed)) && Number(speed) >= 15 && Number(speed) <= 10000;
  const validSample = az.trim() !== '' && el.trim() !== '' && Number.isFinite(Number(az)) &&
    Number.isFinite(Number(el)) && Number(az) >= 0 && Number(az) <= 450 && Number(el) >= 0 && Number(el) <= 180;
  return <details><summary>RC-3040S MANAGEMENT / CALIBRATION</summary>
    <small>Management stops station pointing. Uses the configured native controller; no automatic movement or firmware zero write.</small>
    <button type="button" disabled={!hub || busy} onClick={() => void manage('read')}>READ CONTROLLER (STOP)</button>
    <div>Firmware {identity?.Firmware ?? '—'} · ID {identity?.IdSuffix ?? '—'}</div>
    <div>AZ speed {identity?.AzSpeedRaw ?? '—'} · EL speed {identity?.ElSpeedRaw ?? '—'}</div>
    <label>Raw speed<input type="number" min={15} max={10000} value={speed} onChange={e => setSpeed(e.target.value)} /></label>
    <button type="button" disabled={!hub || busy || !identity || !validSpeed} onClick={() => void manage('speed-az')}>SET AZ SPEED</button>
    <button type="button" disabled={!hub || busy || !identity || !validSpeed} onClick={() => void manage('speed-el')}>SET EL SPEED</button>
    <button type="button" disabled={!hub || busy || !identity} onClick={() => void manage('restart')}>RESTART CONTROLLER</button>
    <label>Measured AZ<input type="number" value={az} onChange={e => setAz(e.target.value)} /></label>
    <label>Measured EL<input type="number" value={el} onChange={e => setEl(e.target.value)} /></label>
    <button type="button" disabled={!hub || busy || !validSample} onClick={() => void manage('calibration-sample')}>COMPARE INDEPENDENT ANGLES</button>
    {reply?.MotorFeedback && <p>Controller C2 AZ {reply.MotorFeedback.AzimuthDegrees} · EL {reply.MotorFeedback.ElevationDegrees}</p>}
    {reply?.AzimuthCorrection != null && <p>Measured minus C2: AZ {reply.AzimuthCorrection.toFixed(2)}° · EL {reply.ElevationCorrection?.toFixed(2)}°</p>}
    <p role="status">{status}</p>
  </details>;
}
