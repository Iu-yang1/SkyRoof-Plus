import { useEffect, useState } from 'react';
import { useUiLanguage } from './ui-language';

type Mission = { callsign: string; mission: string; startUtcMs: number; endUtcMs: number;
  bt: number; amplitude: number; preambleFlags: number; tailFlags: number; invert: boolean; externalKiss: boolean };
type Snapshot = { associatedCommandIds: number[]; beaconWindowEndUtcMs: number; configuration: Mission; commandIds: number[]; selectedCommandId: number | null;
  groups: { index: number; first: number; last: number; received: number }[]; receivedPackets: number;
  conflicts: number; recommendedGroup: number | null; jpeg: string | null; recoveredIntervals: number;
  imageState: string; slots: { id: number; state: string; callsign: string; message: string; observedUtcMs: number }[];
  events: string[]; txState: string; detail: string };
const root = '/api/v1/dsp/arica2';
const defaults: Mission = { callsign: '', mission: 'image', startUtcMs: 0, endUtcMs: 0, bt: 0.5,
  amplitude: 0.5, preambleFlags: 32, tailFlags: 4, invert: false, externalKiss: false };
const utcInput = (ms: number) => ms > 0 ? new Date(ms).toISOString().slice(0, 16) : '';

export function Arica2Workspace({ available }: { available: boolean }) {
  const language = useUiLanguage();
  const l = (en: string, zh: string) => language === 'zh-CN' ? zh : en;
  const [tab, setTab] = useState('image');
  const [snapshot, setSnapshot] = useState<Snapshot>();
  const [config, setConfig] = useState<Mission>(defaults);
  const [editing, setEditing] = useState(false);
  const [command, setCommand] = useState<number | null>(null);
  const [group, setGroup] = useState(0);
  const [slot, setSlot] = useState(1);
  const [message, setMessage] = useState('');
  const [windowEnd, setWindowEnd] = useState(0);
  const [autoWindow, setAutoWindow] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    if (!available) return;
    const abort = new AbortController();
    let polling = false;
    async function poll() {
      if (polling || abort.signal.aborted) return;
      polling = true;
      try {
        const response = await fetch(root + '/' + (command === null ? '' : '?commandId=' + command),
          { credentials: 'include', signal: abort.signal });
        if (!response.ok) throw new Error(await response.text());
        const next = await response.json() as Snapshot;
        if (!abort.signal.aborted) {
          setSnapshot(next);
          if (!editing) setConfig(next.configuration);
        }
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { polling = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 1000);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [available, command, editing]);

  async function request(path: string, method: string, body?: unknown) {
    try {
      const response = await fetch(root + path, { method, credentials: 'include',
        headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
      if (!response.ok) throw new Error(await response.text());
      const next = await response.json() as Snapshot;
      setSnapshot(next);
      return next;
    } catch (e) { setError(String(e)); return undefined; }
  }
  async function send(operation: string) {
    setBusy(true); setError('');
    try { await request('/send', 'POST', { operation, groupIndex: group, slot, message,
      confirmedWindowEndUtcMs: autoWindow && operation !== 'arm-kiss' ? 0 : windowEnd }); }
    finally { setBusy(false); }
  }
  const idle = !busy && snapshot?.txState !== 'Transmitting' && snapshot?.txState !== 'AwaitingResponse';
  const enabled = available && idle && (autoWindow || windowEnd > Date.now());
  const validMessage = /^[\x20-\x7e]{1,8}$/.test(message);
  return <section className="panel">
    <header>ARICA-2 · JS1YSD · 436.830 MHz · GMSK 4800</header>
    <div>{[['image', l('Images', '图像接收')], ['message', l('Messages', '消息交换')],
      ['log', l('Communications', '通信记录')], ['settings', l('Settings', '设置')]].map(([id, text]) =>
      <button key={id} aria-pressed={tab === id} onClick={() => setTab(id)}>{text}</button>)}</div>
    <p role="status">{snapshot?.txState ?? 'RX'} · {snapshot?.detail}</p>
    {error && <p role="alert">{error}</p>}
    {tab === 'image' && <>
      <div style={{ display: 'grid', gridTemplateColumns: 'minmax(0, 65fr) minmax(0, 35fr)', gap: 8 }}>
        <div>{snapshot?.jpeg ? <img style={{ width: '100%', aspectRatio: '4 / 3', objectFit: 'contain' }}
          src={'data:image/jpeg;base64,' + snapshot.jpeg} alt={l('ARICA-2 candidate image', 'ARICA-2 候选图像')} /> :
          <p>{l('Waiting for image packets', '等待图像分包')}</p>}</div>
        <div>
          <select aria-label="Command ID" value={command ?? snapshot?.selectedCommandId ?? ''}
            onChange={e => setCommand(e.target.value === '' ? null : Number(e.target.value))}>
            <option value="">{l('Current capture', '当前会话')}</option>
            {snapshot?.commandIds.map(id => <option key={id} value={id}>0x{id.toString(16).toUpperCase()}</option>)}
          </select>
          <small>{l('Associated commands', '关联指令')}: {snapshot?.associatedCommandIds.map(id => '0x' + id.toString(16).toUpperCase()).join(', ')}</small>
          <p>{snapshot?.receivedPackets ?? 0}/325 · {snapshot?.imageState}
            {snapshot && snapshot.recoveredIntervals >= 0 ? ' · ' + snapshot.recoveredIntervals + '/120 RST' : ''}</p>
          <div>{snapshot?.groups.map(g => <button key={g.index} aria-pressed={group === g.index}
            onClick={() => setGroup(g.index)}>{g.first}–{g.last} · {g.received}/25</button>)}</div>
          <button onClick={() => setGroup(snapshot?.recommendedGroup ?? 0)}>{l('Recommend', '推荐分包组')}</button>
        </div>
      </div>
      <button disabled={!enabled || snapshot?.configuration.mission !== 'image'} onClick={() => void send('image')}>{l('Request selected group', '请求所选组')}</button>
      <button disabled={!available || !idle} onClick={() => { setCommand(null); void request('/capture', 'POST'); }}>{l('New capture', '新建会话')}</button>
      {snapshot?.jpeg && <a download="ARICA-2-candidate.jpg" href={'data:image/jpeg;base64,' + snapshot.jpeg}>{l('Save JPEG', '保存 JPEG')}</a>}
    </>}
    {tab === 'message' && <>
      <p>{snapshot?.configuration.callsign}</p>
      <input value={message} maxLength={8} onChange={e => setMessage(e.target.value)} aria-label="Message" /> {message.length}/8 ASCII
      <button disabled={!enabled || !validMessage || snapshot?.configuration.mission !== 'message'} onClick={() => void send('upload')}>{l('Upload', '上传消息')}</button>
      <button disabled={!enabled || !validMessage || snapshot?.configuration.mission !== 'message'} onClick={() => void send('parrot')}>Parrot</button>
      <button disabled={!enabled || snapshot?.configuration.mission !== 'message'} onClick={() => void send('confirm')}>{l('Refresh slots', '刷新列表')}</button>
      <table><thead><tr><th>ID</th><th>Callsign</th><th>Message</th><th>State</th></tr></thead>
        <tbody>{snapshot?.slots.map(s => <tr key={s.id}><td><button aria-pressed={slot === s.id}
          onClick={() => setSlot(s.id)}>{s.id}</button></td><td>{s.callsign}</td><td>{s.message}</td><td>{s.state}</td></tr>)}</tbody></table>
      <button disabled={!enabled || snapshot?.configuration.mission !== 'message'} onClick={() => void send('download')}>{l('Read slot', '读取选中消息')} {slot}</button>
    </>}
    {tab === 'log' && <pre style={{ whiteSpace: 'pre-wrap' }}>{snapshot?.events.join('\n')}</pre>}
    {tab === 'settings' && <div>
      <p>{l('Enter the published mission interval in UTC. This is not an automatic schedule feed.', '按官方公告填写任务 UTC 时段，当前尚未自动同步公告。')}</p>
      <label>Callsign <input value={config.callsign} maxLength={6} onChange={e => { setEditing(true); setConfig({ ...config, callsign: e.target.value.toUpperCase() }); }} /></label>
      <label>{l('Mission', '任务')} <select value={config.mission} onChange={e => { setEditing(true); setConfig({ ...config, mission: e.target.value }); }}>
        <option value="image">Image</option><option value="message">Message</option></select></label>
      <label>Start UTC <input type="datetime-local" value={utcInput(config.startUtcMs)} onChange={e => { setEditing(true); setConfig({ ...config, startUtcMs: Date.parse(e.target.value + 'Z') || 0 }); }} /></label>
      <label>End UTC <input type="datetime-local" value={utcInput(config.endUtcMs)} onChange={e => { setEditing(true); setConfig({ ...config, endUtcMs: Date.parse(e.target.value + 'Z') || 0 }); }} /></label>
      <label>BT <input type="number" step=".1" value={config.bt} onChange={e => { setEditing(true); setConfig({ ...config, bt: Number(e.target.value) }); }} /></label>
      <label>AF amplitude <input type="number" step=".05" value={config.amplitude} onChange={e => { setEditing(true); setConfig({ ...config, amplitude: Number(e.target.value) }); }} /></label>
      <label>TX flags <input type="number" value={config.preambleFlags} onChange={e => { setEditing(true); setConfig({ ...config, preambleFlags: Number(e.target.value) }); }} /></label>
      <label>Tail flags <input type="number" value={config.tailFlags} onChange={e => { setEditing(true); setConfig({ ...config, tailFlags: Number(e.target.value) }); }} /></label>
      <label><input type="checkbox" checked={config.invert} onChange={e => { setEditing(true); setConfig({ ...config, invert: e.target.checked }); }} /> Invert</label>
      <label><input type="checkbox" checked={config.externalKiss} onChange={e => { setEditing(true); setConfig({ ...config, externalKiss: e.target.checked }); }} />{l('External KISS modem (disable modem PTT/VOX)', '外部 KISS 调制器（关闭调制器 PTT/VOX）')}</label>
      <button disabled={!available || !idle} onClick={async () => { if (await request('/configuration', 'PUT', config)) setEditing(false); }}>{l('Save configuration', '保存设置')}</button>
    </div>}
    <p>{l('After hearing the CW beacon end, mark the observed clear RX window, then send one request.', '确认 CW 信标结束且信道空闲后，标记接收窗口，再发送一次请求。')}</p>
    <button disabled={!available} onClick={() => setWindowEnd(Date.now() + 15000)}>{l('CW ended / mark RX window', 'CW 结束 / 标记接收窗口')}</button>
    <label><input type="checkbox" checked={autoWindow} onChange={e => setAutoWindow(e.target.checked)} />{l('Wait for identified CW beacon (experimental)', '等待已识别 CW 信标（实验）')}</label>
    <small>{snapshot && snapshot.beaconWindowEndUtcMs > Date.now() ? l('CW candidate window available', '已发现候选接收窗口') : ''}</small>
    <button disabled={!available || !idle || windowEnd <= Date.now()} onClick={() => void send('arm-kiss')}>{l('Arm one local KISS request', '允许一次本地 KISS 请求')}</button>
    <button disabled={!available} onClick={() => { setWindowEnd(0); void request('/stop', 'POST'); }}>STOP TX</button>
    {windowEnd > Date.now() && <small> · {Math.ceil((windowEnd - Date.now()) / 1000)} s</small>}
  </section>;
}
