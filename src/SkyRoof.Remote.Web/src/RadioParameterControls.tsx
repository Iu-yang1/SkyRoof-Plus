import { useContext, useRef, useState, useEffect } from 'react';
import { DeviceHubContext, WorkspaceActiveContext } from './host';

const choices: Record<string, string[]> = {
  'HAMLIB_LEVEL:READABLE': [], 'HAMLIB_LEVEL:WRITABLE': [], 'HAMLIB_FUNC:READABLE': [], 'HAMLIB_FUNC:WRITABLE': [],
  'HAMLIB_PARM:READABLE': [], 'HAMLIB_PARM:WRITABLE': [], 'HAMLIB_LEVEL:RFPOWER': [], 'HAMLIB_LEVEL:AGC': [],
  'HAMLIB_FUNC:NB': [],
  RF_GAIN: [], SELECT: ['MAIN', 'SUB'], MODE: ['CENTER', 'FIXED', 'SCROLL-C', 'SCROLL-F'],
  SPAN: ['2500', '5000', '10000', '25000', '50000', '100000', '250000', '500000'],
  EDGE: ['1', '2', '3', '4'], REF: [], SPEED: ['FAST', 'MID', 'SLOW'],
  TX: ['0', '1'], CENTER: ['FILTER', 'CARRIER', 'ABS'], VBW: ['NARROW', 'WIDE'],
  MARKER: ['FILTER', 'CARRIER'], FIXED_EDGE: []
};
type Reply = { Parameter: string; Sub: boolean; Value: string };

export function RadioParameterControls() {
  const hub = useContext(DeviceHubContext);
  const active = useContext(WorkspaceActiveContext);
  const [parameter, setParameter] = useState('RF_GAIN');
  const [custom, setCustom] = useState('HAMLIB_LEVEL:');
  const [sub, setSub] = useState(false);
  const [range, setRange] = useState(1);
  const [edge, setEdge] = useState(1);
  const [value, setValue] = useState('');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const generation = useRef(0);
  useEffect(() => {
    setBusy(false); setStatus(''); setValue('');
    return () => { generation.current++; };
  }, [hub, active]);
  function clearReadback() { setStatus(''); setValue(''); }
  async function access(write: boolean) {
    if (!hub || !active || busy) return;
    const current = ++generation.current;
    setBusy(true); setStatus(write ? 'Applying…' : 'Reading…');
    try {
      const result = await hub.invoke<Reply>(write ? 'WriteRadioParameter' : 'ReadRadioParameter', {
        Parameter: parameter === 'HAMLIB_CUSTOM' ? custom.trim() : parameter, Sub: sub, Value: value.trim(), Range: range, Edge: edge
      });
      if (current !== generation.current) return;
      setValue(result.Value);
      setStatus('Radio readback: ' + result.Parameter + ' = ' + result.Value);
    } catch (error) {
      if (current === generation.current) setStatus(String(error));
    } finally {
      if (current === generation.current) setBusy(false);
    }
  }
  const locked = busy || !hub || !active;
  return <details className="radio-parameters">
    <summary>RADIO PARAMETERS · ICOM / HAMLIB</summary>
    <fieldset disabled={locked}>
      <label>Radio parameter<select value={parameter} onChange={e => {
        setParameter(e.target.value); clearReadback();
      }}>{Object.keys(choices).map(key => <option key={key}>{key}</option>)}<option value="HAMLIB_CUSTOM">Custom Hamlib token</option></select></label>
      {parameter === 'HAMLIB_CUSTOM' && <label>Hamlib token<input value={custom}
        onChange={e => { setCustom(e.target.value); clearReadback(); }} /></label>}
      <label>Receiver<select value={sub ? 'SUB' : 'MAIN'} onChange={e => {
        setSub(e.target.value === 'SUB'); clearReadback();
      }}><option>MAIN</option><option>SUB</option></select></label>
      {parameter === 'FIXED_EDGE' && <>
        <label>Band range<select value={range} onChange={e => { setRange(Number(e.target.value)); clearReadback(); }}>
          <option value={1}>144 MHz</option><option value={2}>430 MHz</option><option value={3}>1200 MHz</option>
        </select></label>
        <label>Edge group<select value={edge} onChange={e => { setEdge(Number(e.target.value)); clearReadback(); }}>
          {[1,2,3,4].map(n => <option key={n}>{n}</option>)}
        </select></label>
      </>}
      <label>Parameter value{(choices[parameter]?.length ?? 0) > 0 ?
        <select value={value} onChange={e => setValue(e.target.value)}>
          <option value="">Select…</option>{(choices[parameter] ?? []).map(v => <option key={v}>{v}</option>)}
        </select> : <input value={value} onChange={e => setValue(e.target.value)}
          placeholder={parameter === 'FIXED_EDGE' ? 'lower upper Hz' : parameter === 'REF' ? '-20…20 dB' : '0…255'} />}
      </label>
      <div className="audio-buttons">
        <button type="button" onClick={() => void access(false)}>READ PARAMETER</button>
        <button type="button" disabled={!value.trim()} onClick={() => void access(true)}>APPLY PARAMETER</button>
      </div>
    </fieldset>
    <small role="status">{status}</small>
    <small>Scope span in Hz; REF in 0.5 dB steps. Hamlib: read supported tokens, then enter HAMLIB_LEVEL:token, HAMLIB_FUNC:token or HAMLIB_PARM:token. SkyCAT RF gain addresses the selected receiver. Writes require Operator or Administrator.</small>
  </details>;
}
