import { useState } from 'react';
import type { HubConnection } from '@microsoft/signalr';
import { DeviceOperation, type DeviceReadback } from './host';

type Props = { hub: HubConnection | null; radio: DeviceReadback | null; mode: string;
  setMode: (mode: string) => void; queue: (action: () => Promise<void>) => void; setRadio: (radio: DeviceReadback) => void };

export function RadioModeControls({ hub, radio, mode, setMode, queue, setRadio }: Props) {
  const [tone, setTone] = useState('67.0');
  return <>
    <label className="mode-select">TX MODE <select value={mode} onChange={event => setMode(event.target.value)}>
      {['USB','LSB','FM','AM','CW','CWR','RTTY','RTTYR','DV','DD','USB-D','LSB-D','FM-D','AM-D','PKTUSB','PKTLSB','PKTFM','PKTAM'].map(value => <option key={value}>{value}</option>)}
    </select></label>
    <label>TX CTCSS Hz<select value={tone} onChange={e => setTone(e.target.value)}>
      <option value="0">Off</option>
      {[67,71.9,74.4,77,79.7,82.5,85.4,88.5,91.5,94.8,97.4,100,103.5,107.2,110.9,114.8,118.8,123,127.3,131.8,136.5,141.3,146.2,151.4,156.7,162.2,167.9,173.8,179.9,186.2,192.8,203.5,210.7,218.1,225.7,233.6,241.8,250.3].map(value =>
        <option key={value} value={value.toFixed(1)}>{value.toFixed(1)}</option>)}
    </select></label>
    <button disabled={!hub} onClick={() => {
      if (!hub) return;
      queue(async () => setRadio(await hub.invoke<DeviceReadback>('ExecuteCatCommand', {
        TransactionId: crypto.randomUUID(), Operation: DeviceOperation.SetCtcss,
        FrequencyHz: 0, Mode: '', AudioSource: '', CtcssTenthsHz: Math.round(Number(tone) * 10)
      })));
    }}>APPLY TX TONE</button>
    <small>{radio?.ConfiguredCtcssTenthsHz == null ? 'TX tone unmanaged' :
      'TX tone policy ' + (radio.ConfiguredCtcssTenthsHz / 10).toFixed(1) + ' Hz · ' + radio.CtcssApplyState}</small>
    <div className="audio-buttons">{(['RX', 'TX'] as const).map(side => <button key={side} disabled={!hub} onClick={() => {
      if (!hub) return;
      queue(async () => setRadio(await hub.invoke<DeviceReadback>('ExecuteCatCommand', {
        TransactionId: crypto.randomUUID(), Operation: side === 'RX' ? DeviceOperation.RxMode : DeviceOperation.TxMode,
        FrequencyHz: 0, Mode: mode, AudioSource: '', DualwatchEnabled: false
      })));
    }}>SET {side} MODE</button>)}
    {radio?.DualwatchEnabled != null && <button disabled={!hub} onClick={() => {
      if (!hub) return;
      const enabled = !radio.DualwatchEnabled;
      queue(async () => setRadio(await hub.invoke<DeviceReadback>('ExecuteCatCommand', {
        TransactionId: crypto.randomUUID(), Operation: DeviceOperation.SetDualwatch,
        FrequencyHz: 0, Mode: '', AudioSource: '', DualwatchEnabled: enabled
      })));
    }}>DUALWATCH {radio.DualwatchEnabled ? 'ON' : 'OFF'}</button>}</div>
  </>;
}
