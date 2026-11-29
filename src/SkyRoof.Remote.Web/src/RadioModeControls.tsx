import type { HubConnection } from '@microsoft/signalr';
import { DeviceOperation, type DeviceReadback } from './host';

type Props = { hub: HubConnection | null; radio: DeviceReadback | null; mode: string;
  setMode: (mode: string) => void; queue: (action: () => Promise<void>) => void; setRadio: (radio: DeviceReadback) => void };

export function RadioModeControls({ hub, radio, mode, setMode, queue, setRadio }: Props) {
  return <>
    <label className="mode-select">TX MODE <select value={mode} onChange={event => setMode(event.target.value)}>
      <option>USB</option><option>LSB</option><option>FM</option><option>AM</option><option>CW</option><option>PKTUSB</option>
    </select></label>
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
