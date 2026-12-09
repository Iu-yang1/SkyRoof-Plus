import { useContext, useEffect, useRef, useState } from 'react';
import { WorkspaceActiveContext } from './host';
import { SatelliteCatalogPicker, type CatalogSelection } from './SatelliteCatalogPicker';
import { TelemetryProfileEditor } from './TelemetryProfileEditor';
import { telemetryProfiles, type TelemetryConfig } from './TelemetryProfiles';
import { useUiLanguage } from './ui-language';
import { stationApi } from './stationApi';
import { artifactUrl, newRecordingId, replayApi, replayJson, uploadReplay,
  type ReplayInfo, type ReplayInput, type ReplayJob, type ReplayKnot, type ReplayResult, type ReplaySpectrum } from './offlineReplayApi';
import { ReplayWaterfall } from './ReplayWaterfall';

const key = 'skyroof.offline-telemetry.v1';
const initialInput: ReplayInput = { recordingId: '', stationRecording: '', format: 'wave', sampleRate: 48000, bigEndian: false, swapIq: false };
type Saved = { config?: TelemetryConfig; input?: ReplayInput; attempt?: string; fingerprint?: string };
function load(): Saved {
  try { return JSON.parse(localStorage.getItem(key) ?? '{}') as Saved; }
  catch { return {}; }
}
const terminal = (s: string) => ['Completed', 'Failed', 'Cancelled', 'Interrupted'].includes(s);
type Page = { lines?: string[]; nextCursor?: string };
type StationFile = { name: string; finalized?: boolean };
type ReplayComparison = { job: ReplayJob; offsetHz?: number; bandwidthHz?: number; verifiedCount?: string;
  failedCrcCount?: string; unverifiedCount?: string; productCount?: string; meanVerifiedSnrDb?: number; };

export function OfflineTelemetryPanel() {
  const active = useContext(WorkspaceActiveContext);
  const zh = useUiLanguage() === 'zh-CN';
  const tr = (en: string, cn: string) => zh ? cn : en;
  const [saved] = useState(load);
  const [config, setConfig] = useState<TelemetryConfig>(saved.config ?? telemetryProfiles['AO-73']);
  const [input, setInput] = useState<ReplayInput>(saved.input ?? initialInput);
  const [fingerprint, setFingerprint] = useState(saved.fingerprint ?? '');
  const [file, setFile] = useState<File>();
  const [stationFiles, setStationFiles] = useState<StationFile[]>([]);
  const [info, setInfo] = useState<ReplayInfo>();
  const [job, setJob] = useState<ReplayJob>();
  const [attempt, setAttempt] = useState(saved.attempt ?? '');
  const [history, setHistory] = useState<ReplayJob[]>([]);
  const [batchOffsets, setBatchOffsets] = useState('');
  const [batchIds, setBatchIds] = useState<string[]>([]);
  const [aricaIds, setAricaIds] = useState('');
  const [segmentManifest, setSegmentManifest] = useState('[]');
  const [comparison, setComparison] = useState<ReplayComparison[]>([]);
  const [first, setFirst] = useState(0);
  const [end, setEnd] = useState(0);
  const [offset, setOffset] = useState(0);
  const [afcSearch, setAfcSearch] = useState(0);
  const [afcConfidence, setAfcConfidence] = useState(8);
  const [bandwidth, setBandwidth] = useState(0);
  const [conjugate, setConjugate] = useState(false);
  const [speed, setSpeed] = useState(0);
  const [utc, setUtc] = useState('');
  const [trackText, setTrackText] = useState('');
  const [historical, setHistorical] = useState('');
  const [track, setTrack] = useState<ReplayKnot[]>([]);
  const [spectrum, setSpectrum] = useState<ReplaySpectrum>();
  const [frames, setFrames] = useState<ReplayResult[]>([]);
  const [products, setProducts] = useState<ReplayResult[]>([]);
  const [selected, setSelected] = useState<ReplayResult>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [detail, setDetail] = useState('');
  const operation = useRef<AbortController | null>(null);

  useEffect(() => {
    localStorage.setItem(key, JSON.stringify({ config, input, attempt, fingerprint }));
  }, [config, input, attempt, fingerprint]);
  useEffect(() => () => operation.current?.abort(), []);
  useEffect(() => {
    if (!attempt || !active) return;
    const abort = new AbortController();
    let pending = false, frameCursor = '0', productCursor = '0';
    setFrames([]); setProducts([]); setSelected(undefined); setJob(undefined);
    async function page(stream: string, cursor: string) {
      return replayApi<Page>('/jobs/' + attempt + '/results?stream=' + stream + '&cursor=' + cursor, { signal: abort.signal });
    }
    async function poll() {
      if (pending || abort.signal.aborted) return;
      pending = true;
      try {
        const [next, f, p] = await Promise.all([
          replayApi<ReplayJob>('/jobs/' + attempt, { signal: abort.signal }),
          page('frames', frameCursor), page('products', productCursor)]);
        if (abort.signal.aborted) return;
        setJob(next);
        frameCursor = f.nextCursor ?? '0'; productCursor = p.nextCursor ?? '0';
        const decodedFrames = (f.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedFrames.length) setFrames(old => [...old, ...decodedFrames].slice(-500));
        const decodedProducts = (p.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedProducts.length) setProducts(old => [...old, ...decodedProducts].slice(-200));
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 900);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [attempt, active]);

  async function run(action: (signal: AbortSignal) => Promise<void>) {
    if (operation.current) return;
    const controller = new AbortController();
    operation.current = controller; setBusy(true); setError('');
    try { await action(controller.signal); }
    catch (e) { if (!controller.signal.aborted) setError(String(e)); }
    finally { operation.current = null; setBusy(false); }
  }
  function changeInput(next: ReplayInput) {
    setInput(next); setInfo(undefined); setSpectrum(undefined);
  }
  function pickFile(next?: File) {
    setFile(next);
    if (!next) return;
    const fp = [next.name, next.size, next.lastModified].join(':');
    const id = fp === fingerprint && input.recordingId ? input.recordingId : newRecordingId();
    setFingerprint(fp);
    changeInput({ ...input, recordingId: id, stationRecording: '',
      metadataJson: '', format: /\.if\.wav$/i.test(next.name) ? 'real-if' : /\.sigmf-data$/i.test(next.name) ? 'sigmf' : /\.(wav|rf64)$/i.test(next.name) ? 'wave' : 'cf32' });
  }
  async function inspect(signal: AbortSignal) {
    if (file && !input.stationRecording) await uploadReplay(file, input.recordingId, bytes => setDetail(bytes + ' / ' + file.size + ' bytes'), signal);
    const next = await replayApi<ReplayInfo>('/inspect', replayJson(input, signal));
    setInfo(next); if (next.input) setInput(next.input); setFirst(0); setEnd(Number(next.sampleCount) / next.sampleRate);
    if (next.metadataJson) {
      const metadata = JSON.parse(next.metadataJson) as { startUtc?: string };
      if (metadata.startUtc) setUtc(metadata.startUtc);
    }
    setDetail(next.metadataJson ? ((JSON.parse(next.metadataJson) as { warning?: string }).warning ?? '') : ''); setSpectrum(undefined);
  }
  function range() {
    if (!info) throw new Error('Inspect recording first.');
    return { firstSample: Math.round(first * info.sampleRate),
      endSample: Math.min(Number(info.sampleCount), Math.round(end * info.sampleRate)) };
  }
  function parseTrack() {
    const points = trackText.trim() ? JSON.parse(trackText) as ReplayKnot[] : [];
    if (!Array.isArray(points) || points.some(p => !Number.isSafeInteger(p.sampleIndex) || !Number.isFinite(p.offsetHz)))
      throw new Error('Expected [{sampleIndex,offsetHz},…].');
    setTrack(points); return points;
  }
  function buildRequest(segments = false) {
    return {
      input, profile: { ...config, enabled: true, input: 'iq-cf32', kissPort: 0, uploadSatnogs: false },
      ...(segments ? {} : range()), offsetHz: offset, ...(bandwidth > 0 ? { bandwidthHz: bandwidth } : {}),
      conjugate, speed, recordingStartUtc: utc, frequencyTrack: parseTrack(), afcSearchHz: afcSearch, afcMinPeakDb: afcConfidence,
      ...(historical.trim() ? { historicalDoppler: JSON.parse(historical) as unknown } : {})
    };
  }
  async function start(signal: AbortSignal) {
    const next = await replayApi<ReplayJob>('/start', replayJson(buildRequest(), signal));
    setAttempt(next.attemptId); setJob(next);
  }
  async function startBatch(signal: AbortSignal) {
    const offsets = batchOffsets.split(',').map(s => s.trim()).filter(Boolean).map(Number);
    if (!offsets.length || offsets.some(v => !Number.isFinite(v))) throw new Error('Enter comma-separated offsets in Hz.');
    const base = buildRequest();
    const reply = await replayApi<{entries?: {index?: number; job?: ReplayJob; error?: string}[]}>('/batch',
      replayJson({sessionId: newRecordingId(), attempts: offsets.map(offsetHz => ({...base, offsetHz}))}, signal));
    const entries = reply.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId));
    setHistory(old => [...jobs, ...old]);
    if (jobs.length) setAttempt(jobs[0].attemptId);
    setDetail(entries.filter(e => e.error).map(e => (e.index ?? 0) + ': ' + e.error).join('\n'));
  }
  async function compare(signal: AbortSignal) {
    const ids = batchIds.length ? [...batchIds] : history.filter(j => j.sessionId === job?.sessionId).map(j => j.attemptId);
    if (attempt && !ids.includes(attempt)) ids.push(attempt);
    const reply = await replayApi<{ comparisons?: ReplayComparison[] }>('/compare', replayJson({ attemptIds: ids }, signal));
    setComparison(reply.comparisons ?? []);
  }
  async function startSegments(signal: AbortSignal) {
    const segments = JSON.parse(segmentManifest) as unknown[];
    if (!Array.isArray(segments) || !segments.length) throw new Error('Add recordings to the segment manifest.');
    const result = await replayApi<{entries?: {job?: ReplayJob; error?: string}[]}>('/segments',
      replayJson({...buildRequest(true), input: {format: 'segments', segments}}, signal));
    const entries = result.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId)); setHistory(old => [...jobs, ...old]);
    if (jobs.length) setAttempt(jobs[0].attemptId);
    setDetail(entries.filter(e => e.error).map(e => e.error).join('\n'));
  }
  function addSegment() {
    try {
      const items = JSON.parse(segmentManifest) as unknown[];
      setSegmentManifest(JSON.stringify([...items, {input, continuousWithPrevious: false, startUtc: utc}], null, 2));
    } catch (error) { setError(String(error)); }
  }
  async function recoverArica(signal: AbortSignal) {
    const attemptIds = aricaIds.split(',').map(s => s.trim()).filter(Boolean);
    const next = await replayApi<ReplayJob>('/recover-arica', replayJson({attemptIds}, signal));
    setHistory(old => [next, ...old]); setAttempt(next.attemptId);
  }
  async function control(operationName: string) {
    try { setJob(await replayApi<ReplayJob>('/jobs/' + attempt + '/control/' + operationName, { method: 'POST' })); }
    catch (e) { setError(String(e)); }
  }
  function loadProfile(selection: CatalogSelection) {
    const profile = selection.transmitter.telemetry;
    if (!profile) return;
    const { source, ...settings } = profile;
    setDetail(source);
    setConfig(old => ({ ...old, ...settings, noradId: selection.satellite.norad,
      satellite: selection.satellite.name, transmitter: selection.transmitter.description,
      downlinkHz: selection.transmitter.link.downlinkLowHz, differential: profile.differentialMode === 'differential' }));
  }
  const current = Number(job?.samplesConsumed ?? 0), jobFirst = Number(job?.firstSample ?? 0);
  const progress = job ? Math.max(0, Math.min(1, (current - jobFirst) / Math.max(1, Number(job.endSample) - jobFirst))) : 0;
  return <section className="panel">
    <header>{tr('OFFLINE TELEMETRY DECODER', '离线遥测解码')}</header>
    <small>{tr('Independent recording / attempt; no live radio or KISS control.', '独立录制与解码尝试；不控制实时电台或 KISS。')}</small>
    <details open><summary>{tr('Recording', '录制文件')}</summary>
      <input type="file" accept=".wav,.rf64,.sigmf-data,.iq,.cf32,.cs16,.cu8,.raw,.bin" onChange={e => pickFile(e.target.files?.[0])}/>
      <button disabled={busy} onClick={() => void run(async () => {
        const result = await stationApi<{ files?: StationFile[] }>('recording/list', { limit: 100, beforeName: '' });
        setStationFiles((result.files ?? []).filter(f => f.finalized));
      })}>{tr('Station recordings', '台站录制库')}</button>
      <select value={input.stationRecording} onChange={e => { setFile(undefined); changeInput({ ...input, stationRecording: e.target.value, recordingId: '', metadataJson: '', format: 'wave' }); }}>
        <option value="">{tr('Uploaded file', '上传文件')}</option>{stationFiles.map(f => <option key={f.name}>{f.name}</option>)}
      </select>
      <label>{tr('Format', '格式')} <select value={input.format} onChange={e => changeInput({ ...input, format: e.target.value })}>
        {['wave','real-if','sigmf','cf32','cs16','cu8'].map(v => <option key={v}>{v}</option>)}</select></label>
      {!['wave','real-if','sigmf'].includes(input.format) && <><label>Fs <input type="number" value={input.sampleRate} onChange={e => changeInput({ ...input, sampleRate: Number(e.target.value) })}/></label>
      <label><input type="checkbox" checked={input.bigEndian} onChange={e => changeInput({ ...input, bigEndian: e.target.checked })}/> Big endian</label></>}
      <label>{tr('Recording metadata (.json / .sigmf-meta)', '录制元数据（.json / .sigmf-meta）')} <input type="file" accept=".json,.sigmf-meta" onChange={e => {
        const sidecar = e.target.files?.[0];
        if (sidecar) void sidecar.text().then(metadataJson => changeInput({ ...input, metadataJson })).catch(error => setError(String(error)));
      }}/></label>
      <label><input type="checkbox" checked={input.swapIq} onChange={e => changeInput({ ...input, swapIq: e.target.checked })}/> {tr('Swap IQ','交换 IQ')}</label>
      <button disabled={busy || (!input.recordingId && !input.stationRecording)} onClick={() => void run(inspect)}>{tr('Import / inspect', '导入／检查')}</button>
      {busy && <button onClick={() => operation.current?.abort()}>{tr('Cancel operation','取消操作')}</button>}
      {info && <small>{info.sampleRate} S/s · {info.sampleCount} complex samples</small>}
      <label>UTC <input placeholder="2026-12-09T00:00:00Z" value={utc} onChange={e => setUtc(e.target.value)}/></label>
    </details>
    <SatelliteCatalogPicker available={Boolean(active)} onSelect={loadProfile} purpose="telemetry"/>
    <TelemetryProfileEditor config={config} onChange={setConfig} offline/>
    <details open><summary>{tr('Spectrum and tuning','频谱与调谐')}</summary>
      <label>{tr('Start (s)','起点 (s)')} <input type="number" min="0" step=".1" value={first} onChange={e => setFirst(Number(e.target.value))}/></label>
      <label>{tr('End (s)','终点 (s)')} <input type="number" min="0" step=".1" value={end} onChange={e => setEnd(Number(e.target.value))}/></label>
      <label>{tr('Offset Hz','频移 Hz')} <input type="number" value={offset} onChange={e => setOffset(Number(e.target.value))}/></label>
      <label>{tr('Bandwidth Hz (0 auto)','带宽 Hz（0 自动）')} <input type="number" min="0" value={bandwidth} onChange={e => setBandwidth(Number(e.target.value))}/></label>
      <label>{tr('Spectral AFC search ±Hz (0 off)','频谱 AFC 搜索 ±Hz（0 关闭）')} <input type="number" min="0" value={afcSearch} onChange={e => setAfcSearch(Number(e.target.value))}/></label>
      <label>{tr('AFC peak/noise threshold dB','AFC 峰值/噪声阈值 dB')} <input type="number" min="1" value={afcConfidence} onChange={e => setAfcConfidence(Number(e.target.value))}/></label>
      <label><input type="checkbox" checked={conjugate} onChange={e => setConjugate(e.target.checked)}/> {tr('Conjugate IQ','复共轭 IQ')}</label>
      <button disabled={!info || busy} onClick={() => void run(async signal => {
        parseTrack();
        setSpectrum(await replayApi<ReplaySpectrum>('/spectrum', replayJson({ input, ...range(), fftSize: 1024, rows: 128 }, signal)));
      })}>{tr('Scan selected range','扫描选定区间')}</button>
      {spectrum && <ReplayWaterfall spectrum={spectrum} offset={offset} track={track} onTune={setOffset}/>}
      <details><summary>{tr('Frequency trajectory (recording sample coordinates)','频率轨迹（录制样本坐标）')}</summary>
        <textarea rows={3} value={trackText} onChange={e => setTrackText(e.target.value)} placeholder='[{"sampleIndex":0,"offsetHz":-1000}]'/>
      </details>
      <details><summary>{tr('Historical orbit Doppler','历史轨道多普勒')}</summary>
        <small>{tr('Use recorded TLE, UTC, site and recording center; leave explicit frequency track empty. Already corrected recordings must set alreadyDopplerCorrected.', '填写录制历元对应 TLE、UTC、台站与录制中心频率；手动轨迹留空。已补偿的录制请设置 alreadyDopplerCorrected。')}</small>
        <textarea rows={5} value={historical} onChange={e => setHistorical(e.target.value)}
          placeholder='{"tleLine1":"","tleLine2":"","latitudeDegrees":0,"longitudeDegrees":0,"heightMetres":0,"carrierHz":145935000,"centerHz":145935000,"stepSeconds":1}'/>
      </details>
    </details>
    <label>{tr('Speed','速度')} <select value={speed} onChange={e => setSpeed(Number(e.target.value))}>{[0,1,2,4,8].map(v => <option key={v} value={v}>{v ? v+'×' : 'MAX'}</option>)}</select></label>
    <button disabled={!info || busy} onClick={() => void run(start)}>{tr('New decode attempt','新建解码尝试')}</button>
    <button disabled={!job || job.state !== 'Running'} onClick={() => void control('pause')}>{tr('Pause','暂停')}</button>
    <button disabled={!job || job.state !== 'Paused'} onClick={() => void control('resume')}>{tr('Resume','恢复')}</button>
    <button disabled={!job || terminal(job.state)} onClick={() => void control('stop')}>{tr('Stop','停止')}</button>
    <button disabled={busy} onClick={() => void run(async signal => setHistory((await replayApi<{jobs?: ReplayJob[]}>('/jobs', {signal})).jobs ?? []))}>{tr('History','历史任务')}</button>
    <select value={attempt} onChange={e => setAttempt(e.target.value)}><option value="">{tr('Select attempt','选择解码尝试')}</option>
      {job && !history.some(j => j.attemptId === job.attemptId) && <option value={job.attemptId}>{job.satellite} · {job.attemptId.slice(0,8)}</option>}
      {history.map(j => <option key={j.attemptId} value={j.attemptId}>{j.satellite} · {j.state} · {j.attemptId.slice(0,8)}</option>)}</select>
    {job && <p role="status">{job.state} · {(100*progress).toFixed(1)}% · {job.detail}<progress max={1} value={progress}/></p>}
    {(error || detail) && <p role={error ? 'alert' : 'status'}>{error || detail}</p>}
    <details><summary>{tr('Batch / parameter comparison', '批量解码／参数比较')}</summary>
      <label>{tr('Offset sweep (Hz, comma-separated)', '频偏扫描（Hz，逗号分隔）')} <input value={batchOffsets} onChange={e => setBatchOffsets(e.target.value)} placeholder="-800,0,800"/></label>
      <button disabled={!info || busy} onClick={() => void run(startBatch)}>{tr('Start grouped attempts','启动同组尝试')}</button>
      <button disabled={busy || (!attempt && !batchIds.length)} onClick={() => void run(compare)}>{tr('Compare attempts','比较解码结果')}</button>
      <table><thead><tr><th>{tr('Attempt','尝试')}</th><th>Hz</th><th>CRC OK</th><th>CRC FAIL</th><th>?</th><th>SNR dB</th><th>{tr('Products','产物')}</th></tr></thead>
        <tbody>{comparison.map(c => <tr key={c.job.attemptId}><td><button onClick={() => setAttempt(c.job.attemptId)}>{c.job.attemptId.slice(0,8)} · {c.job.state}</button></td>
          <td>{c.offsetHz ?? 0}</td><td>{c.verifiedCount ?? 0}</td><td>{c.failedCrcCount ?? 0}</td><td>{c.unverifiedCount ?? 0}</td><td>{c.meanVerifiedSnrDb?.toFixed(2) ?? '—'}</td><td>{c.productCount ?? 0}</td></tr>)}</tbody></table>
    </details>
    <details open><summary>{tr('Frames (latest 500; complete archive retained)','遥测帧（最近 500 条；完整归档保留）')}</summary>
      <div className="digital-messages">{frames.map((f,i) => <button key={i} onClick={() => setSelected(f)}>
        {f.recordingSeconds?.toFixed(2)} s · {f.framing} · {f.crcValid === true ? 'CRC OK' : f.crcValid === false ? 'CRC FAIL' : 'UNVERIFIED'} · {f.snrDb?.toFixed(1)} dB
      </button>)}</div>
      {selected && <><p>{selected.capturedUtc || tr('UTC unknown','UTC 未知')} · CFO {selected.cfoHz?.toFixed(1)} Hz · {selected.note}</p>
        <table><tbody>{selected.fields?.map((f,i) => <tr key={i}><th>{f.name}</th><td>{f.value}</td></tr>)}</tbody></table>
        <textarea readOnly rows={4} value={selected.hex ?? ''}/>{Boolean(selected.aricaMessage) && <pre>{JSON.stringify(selected.aricaMessage,null,2)}</pre>}</>}
    </details>
    <details><summary>{tr('Segmented recording session','多分段录制会话')}</summary>
      <button disabled={!info} onClick={addSegment}>{tr('Add inspected recording','添加已检查录制')}</button>
      <textarea rows={6} value={segmentManifest} onChange={e => setSegmentManifest(e.target.value)}/>
      <small>{tr('Set continuousWithPrevious only for phase-continuous files. Gaps, retunes and sample-rate changes start independent attempts.','仅在相位连续时设置 continuousWithPrevious；缺口、重调谐与采样率变化会创建独立尝试。')}</small>
      <button disabled={busy} onClick={() => void run(startSegments)}>{tr('Start segment session','启动分段会话')}</button>
    </details>
    <details><summary>{tr('ARICA-2 joint recovery','ARICA-2 联合恢复')}</summary>
      <label>{tr('Completed source attempt IDs (comma-separated)','已完成的源 Attempt ID（逗号分隔）')} <input value={aricaIds} onChange={e => setAricaIds(e.target.value)}/></label>
      <button disabled={!attempt} onClick={() => setAricaIds(old => [...new Set([...old.split(',').map(s => s.trim()).filter(Boolean), attempt])].join(','))}>{tr('Add selected attempt','添加当前尝试')}</button>
      <button disabled={busy || !aricaIds.trim()} onClick={() => void run(recoverArica)}>{tr('Recover images','联合恢复图像')}</button>
      <small>{tr('Only CRC-valid overlapping evidence is associated. Source archives remain unchanged.','仅关联 CRC 有效且重叠证据一致的分包；原始归档不变。')}</small>
    </details>
    <details open><summary>{tr('Products and exports','媒体与导出')}</summary>
      {products.map((p,i) => <div key={i}>{p.label} {p.received}/{p.expected} {p.complete ? '✓' : ''}
        {[p.file,p.contiguous,p.partial].filter((name): name is string => !!name).map(name => <a key={name} href={artifactUrl(attempt,name)} target="_blank" rel="noreferrer"> {name} </a>)}</div>)}
      {attempt && <><a href={artifactUrl(attempt,'frames.jsonl')}> frames.jsonl </a><a href={artifactUrl(attempt,'products.jsonl')}> products.jsonl </a></>}
    </details>
  </section>;
}
