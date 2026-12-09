import { useContext, useEffect, useRef, useState } from 'react';
import { WorkspaceActiveContext } from './host';
import { SatelliteCatalogPicker } from './SatelliteCatalogPicker';
import { TelemetryProfileEditor } from './TelemetryProfileEditor';
import { useUiLanguage } from './ui-language';
import { stationApi } from './stationApi';
import { artifactUrl, newRecordingId, replayApi, replayJson,
  type ReplayJob, type ReplayResult, type ReplaySpectrum } from './offlineReplayApi';
import { useReplayRecording,load,presets,initialInput } from './useReplayRecording';
import { ReplayWaterfall } from './ReplayWaterfall';
import { useReplayAutoRecovery } from './useReplayAutoRecovery';
import { ReplayCorrections, ReplaySegmentList, ReplayRecoveryList, newSegment } from './ReplayAdvancedControls';

const key = 'skyroof.offline-telemetry.v2';
type Page = { lines?: string[]; nextCursor?: string };
type ReplayComparison = { job: ReplayJob; offsetHz?: number; bandwidthHz?: number; verifiedCount?: string;
  failedCrcCount?: string; unverifiedCount?: string; productCount?: string; meanVerifiedSnrDb?: number; };

function useReplayWorkbench() {
  const active = useContext(WorkspaceActiveContext);
  const zh = useUiLanguage() === 'zh-CN';
  const tr = (en: string, cn: string) => zh ? cn : en;
  const [saved] = useState(load);
  const [tab, setTab] = useState('signal');
  const [job, setJob] = useState<ReplayJob>();
  const [attempt, setAttempt] = useState(saved.attempt ?? '');
  const [history, setHistory] = useState<ReplayJob[]>([]);
  const [batchOffsets, setBatchOffsets] = useState('');
  const [batchIds, setBatchIds] = useState<string[]>([]);
  const [transportJobs,setTransportJobs]=useState<ReplayJob[]>([]);
  const transportIds=transportJobs.map(j=>j.attemptId).join(',');
  const [aricaIds, setAricaIds] = useState<string[]>([]);
  const [autoRecover,setAutoRecover]=useState(true);
  const [autoRecoveryJobs,setAutoRecoveryJobs]=useState<string[]>([]);
  const [comparison, setComparison] = useState<ReplayComparison[]>([]);
  const [frames, setFrames] = useState<ReplayResult[]>([]);
  const [products, setProducts] = useState<ReplayResult[]>([]);
  const [selected, setSelected] = useState<ReplayResult>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [detail, setDetail] = useState('');
  const operation = useRef<AbortController | null>(null);

  const recording=useReplayRecording({saved,run,busy,setTab,setDetail,tr});
  const {config,input,fingerprint,file,info,segments,setSegments,first,end,offset,afcSearch,afcConfidence,bandwidth,conjugate,speed,utc,historical,autoTune,track}=recording;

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

  useEffect(()=>{
    if(!transportIds||!active)return;
    const abort=new AbortController();
    let pending=false;
    async function pollGroup(){
      if(pending||abort.signal.aborted)return;
      pending=true;
      try{
        const jobs=await Promise.all(transportIds.split(',').map(id=>replayApi<ReplayJob>('/jobs/'+id,{signal:abort.signal})));
        if(!abort.signal.aborted)setTransportJobs(jobs);
      }catch(e){if(!abort.signal.aborted)setError(String(e));}
      finally{pending=false;}
    }
    void pollGroup();
    const timer=window.setInterval(()=>void pollGroup(),900);
    return()=>{abort.abort();window.clearInterval(timer);};
  },[transportIds,active]);

  useReplayAutoRecovery({ids:autoRecoveryJobs,enabled:autoRecover&&Boolean(active),onComplete:job=>{setHistory(old=>[job,...old]);setAttempt(job.attemptId);setJob(job);setTransportJobs([job]);setTab('results');},onFinished:()=>setAutoRecoveryJobs([]),onError:setError});

  async function run(action: (signal: AbortSignal) => Promise<void>) {
    if (operation.current) return;
    const controller = new AbortController();
    operation.current = controller; setBusy(true); setError('');
    try { await action(controller.signal); }
    catch (e) { if (!controller.signal.aborted) setError(String(e)); }
    finally { operation.current = null; setBusy(false); }
  }
  function range() {
    if (!info) throw new Error('Inspect recording first.');
    return { firstSample: Math.round(first * info.sampleRate),
      endSample: Math.min(Number(info.sampleCount), Math.round(end * info.sampleRate)) };
  }
  function parseTrack() {
    const points = [...track].sort((a,b)=>a.sampleIndex-b.sampleIndex);
    if (points.some(p=>!Number.isSafeInteger(p.sampleIndex)||p.sampleIndex<0||!Number.isFinite(p.offsetHz)) || new Set(points.map(p=>p.sampleIndex)).size!==points.length)
      throw new Error('Enter unique, valid trajectory times and frequencies.');
    return points;
  }
  function buildRequest(segmented = false) {
    return {
      input, profile: { ...config, enabled: true, input: 'iq-cf32', kissPort: 0, uploadSatnogs: false },
      ...(segmented ? {} : range()), offsetHz: offset, ...(bandwidth > 0 ? { bandwidthHz: bandwidth } : {}),
      conjugate, speed, recordingStartUtc: utc, frequencyTrack: parseTrack(), afcSearchHz: afcSearch, afcMinPeakDb: afcConfidence,
      autoTune: autoTune && !historical && !track.length, ...(historical ? { historicalDoppler: {...historical,centerTrack:[...historical.centerTrack].sort((a,b)=>a.sampleIndex-b.sampleIndex)} } : {})
    };
  }
  async function start(signal: AbortSignal) {
    if (segments.length) { await startSegments(signal); return; }
    const next = await replayApi<ReplayJob>('/start', replayJson(buildRequest(), signal));
    setHistory(old=>[next,...old.filter(j=>j.attemptId!==next.attemptId)]);
    setAttempt(next.attemptId); setJob(next);setTransportJobs([next]);
  }
  async function startBatch(signal: AbortSignal) {
    const offsets = batchOffsets.split(',').map(s => s.trim()).filter(Boolean).map(Number);
    if (!offsets.length || offsets.some(v => !Number.isFinite(v))) throw new Error('Enter comma-separated offsets in Hz.');
    const base = buildRequest();
    const reply = await replayApi<{entries?: {index?: number; job?: ReplayJob; error?: string}[]}>('/batch',
      replayJson({sessionId: newRecordingId(), attempts: offsets.map(offsetHz => ({...base, offsetHz, autoTune:false}))}, signal));
    const entries = reply.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId));setTransportJobs(jobs);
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
    if(!segments.length)throw new Error('Add recording files.');
    for(const segment of segments){
      const metadata=segment.info.metadataJson?JSON.parse(segment.info.metadataJson) as {events?:{noradId?:number}[]}: {};
      if(metadata.events?.some(e=>e.noradId&&e.noradId!==config.noradId))throw new Error('Selected recordings contain different satellites. Decode them separately.');
    }
    const manifest=segments.map(({input,continuousWithPrevious,startUtc,centerHz,offsetHz},i)=>({input,continuousWithPrevious:i>0&&continuousWithPrevious,startUtc,centerHz,offsetHz}));
    const result = await replayApi<{entries?: {job?: ReplayJob; error?: string}[]}>('/segments',
      replayJson({...buildRequest(true), input: {format: 'segments', segments:manifest}}, signal));
    const entries = result.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId));setTransportJobs(jobs); setHistory(old => [...jobs, ...old]);
    setAutoRecoveryJobs(autoRecover&&config.noradId===68796&&jobs.length>1?jobs.map(j=>j.attemptId):[]);
    if (jobs.length) {setAttempt(jobs[0].attemptId);setJob(jobs[0]);}
    setDetail(entries.filter(e => e.error).map(e => e.error).join('\n'));
  }
  function addSegment() {
    if(info)setSegments(old=>[...old,newSegment(file?.name||input.stationRecording||'Recording',info,input,utc)]);
  }
  async function recoverArica(signal: AbortSignal) {
    const next = await replayApi<ReplayJob>('/recover-arica', replayJson({attemptIds:aricaIds}, signal));
    setHistory(old => [next, ...old]); setAttempt(next.attemptId); setJob(next);setTransportJobs([next]);setTab('results');
  }
  async function control(operationName: string) {
    try {
      const targets=(transportJobs.length?transportJobs:job?[job]:[]).filter(j=>operationName==='pause'?j.state==='Running':
        operationName==='resume'?j.state==='Paused':['Ready','Running','Paused'].includes(j.state));
      const updated=await Promise.all(targets.map(j=>replayApi<ReplayJob>('/jobs/'+j.attemptId+'/control/'+operationName,{method:'POST'})));
      setTransportJobs(old=>old.map(j=>updated.find(v=>v.attemptId===j.attemptId)??j));
      const selected=updated.find(j=>j.attemptId===attempt);if(selected)setJob(selected);
    } catch (e) { setError(String(e)); }
  }
  const current = Number(job?.samplesConsumed ?? 0);
  const transport=transportJobs.length?transportJobs:job?[job]:[];
  const groupDuration=transport.reduce((sum,j)=>sum+Math.max(0,Number(j.endSample??0)-Number(j.firstSample??0))/Math.max(1,j.sampleRate),0);
  const groupConsumed=transport.reduce((sum,j)=>sum+Math.max(0,Math.min(Number(j.samplesConsumed??0),Number(j.endSample??0))-Number(j.firstSample??0))/Math.max(1,j.sampleRate),0);
  const progress=groupDuration>0?Math.min(1,groupConsumed/groupDuration):0;
  const canPause=transport.some(j=>j.state==='Running'),canResume=transport.some(j=>j.state==='Paused'),
    canStop=transport.some(j=>['Ready','Running','Paused'].includes(j.state));
  const hasSource = Boolean(input.recordingId || input.stationRecording);
  const duration = info ? Number(info.sampleCount) / info.sampleRate : 0;
  const selectedJobCurrent = job && job.recordingId === info?.input?.recordingId;
  return {...recording,active,tr,tab,setTab,job,attempt,setAttempt,history,setHistory,batchOffsets,setBatchOffsets,batchIds,aricaIds,setAricaIds,autoRecover,setAutoRecover,comparison,frames,products,selected,setSelected,busy,error,setError,detail,operation,current,progress,canPause,canResume,canStop,groupDuration,groupConsumed,transportJobs,hasSource,duration,selectedJobCurrent,run,range,parseTrack,start,startBatch,compare,startSegments,addSegment,recoverArica,control};
}

export function OfflineTelemetryPanel() {
  const {pendingGroup,config,setConfig,input,file,stationFiles,setStationFiles,info,segments,setSegments,first,setFirst,end,setEnd,offset,setOffset,afcSearch,setAfcSearch,afcConfidence,setAfcConfidence,bandwidth,setBandwidth,conjugate,setConjugate,speed,setSpeed,utc,setUtc,historical,setHistorical,autoTune,setAutoTune,track,setTrack,spectrum,setSpectrum,changeInput,resetRecording,pickFiles,inspectSource,inspect,loadProfile,setFile,active,tr,tab,setTab,job,attempt,setAttempt,history,setHistory,batchOffsets,setBatchOffsets,batchIds,aricaIds,setAricaIds,autoRecover,setAutoRecover,comparison,frames,products,selected,setSelected,busy,error,setError,detail,operation,current,progress,hasSource,duration,selectedJobCurrent,run,range,parseTrack,start,startBatch,compare,startSegments,addSegment,recoverArica,control}=useReplayWorkbench();
  return <section className="replay-workbench" aria-label={tr('Offline telemetry decoder','离线遥测解码')}>
    <div className="replay-source">
      <input disabled={busy} aria-label={tr("Open IQ recording","打开 IQ 录制")} type="file" multiple accept=".wav,.rf64,.sigmf-data,.sigmf-meta,.json,.iq,.cf32,.cs16,.cu8,.raw,.bin" onChange={e => void pickFiles(e.target.files).catch(error=>setError(String(error)))}/>
      <button disabled={busy} onClick={() => void run(async () => {
        const result = await stationApi<{ files?: {name:string;finalized?:boolean}[] }>('recording/list', { limit: 100, beforeName: '' });
        setStationFiles((result.files ?? []).filter(f => f.finalized));
      })}>{tr('Station recordings', '台站录制库')}</button>
      <select disabled={busy} value={input.stationRecording} onChange={e => { const name = e.target.value; setFile(undefined); setSegments([]); resetRecording(); const next = {...initialInput, stationRecording: name, format: /\.if\.wav$/i.test(name) ? "real-if" : "wave"}; changeInput(next); if (name) void run(signal => inspectSource(next, undefined, signal, true)); }}>
        <option value="">{tr('Uploaded file', '上传文件')}</option>{stationFiles.map(f => <option key={f.name}>{f.name}</option>)}
      </select>

      <span className="replay-source-info">{segments.length ? segments.length+' '+tr('recordings','份录制') : file?.name ?? input.stationRecording ?? ''}{info && <> · {info.sampleRate.toLocaleString()} S/s · {duration.toFixed(1)} s</>}</span>
    </div>
    <div className="replay-transport">
      <div className="replay-actions">
        <button className="replay-primary" disabled={!info || busy || config.noradId <= 0} onClick={() => void run(start)}>{tr('Start decoding','开始解码')}</button>
        <button disabled={!canPause} onClick={() => void control('pause')}>{tr('Pause','暂停')}</button>
        <button disabled={!canResume} onClick={() => void control('resume')}>{tr('Resume','恢复')}</button>
        <button disabled={!canStop} onClick={() => void control('stop')}>{tr('Stop','停止')}</button>
        {busy && <button onClick={() => operation.current?.abort()}>{tr('Cancel operation','取消操作')}</button>}
        <label>{tr('Next run speed','下次解码速度')} <select value={speed} onChange={e => setSpeed(Number(e.target.value))}>{[0,1,2,4,8].map(v => <option key={v} value={v}>{v ? v+'×' : 'MAX'}</option>)}</select></label>
        <progress max={1} value={progress}/><span>{transportJobs.length>1?groupConsumed.toFixed(1):selectedJobCurrent && job?.sampleRate ? (current/job.sampleRate).toFixed(1) : first.toFixed(1)} / {(transportJobs.length>1?groupDuration:duration).toFixed(1)} s {transportJobs.length>1&&`(${transportJobs.length} files)`}</span>
      </div>
      <div className="replay-range">
        <label>{tr('Decode from (s)','解码起点（秒）')} <input type="number" min="0" max={duration} step=".1" value={first} onChange={e => setFirst(Number(e.target.value))}/></label>
        <input aria-label={tr('Decode start position','解码起点位置')} type="range" min={0} max={Math.max(.001,duration)} step={.01} value={first} disabled={!info || busy} onChange={e => {const value=Math.min(Number(e.target.value), Math.max(0,duration-1/(info?.sampleRate??48000))); setFirst(value); if(value>=end)setEnd(duration);}}/>
        <label>{tr('End (s)','终点（秒）')} <input type="number" min="0" step=".1" value={end} onChange={e => setEnd(Number(e.target.value))}/></label>
        <button disabled={!info} onClick={() => {setFirst(0);setEnd(duration);}}>{tr('Whole recording','整段录制')}</button>
      </div>
    </div>
    <nav className="replay-tabs" aria-label={tr('Replay views','回放视图')}>
      {[['signal',tr('Signal & decode','信号与解码')],['results',tr('Results','遥测结果')],['advanced',tr('Advanced','高级设置')],['tools',tr('Analysis tools','分析工具')]].map(([id,label])=><button key={id} aria-pressed={tab===id} onClick={()=>setTab(id)}>{label}</button>)}
    </nav>
    <div className="replay-content">
      {tab === 'signal' && <div className="replay-signal">
        <div className="replay-profile">
          <label>{tr('Preset','卫星预设')} <select disabled={busy} value={Object.values(presets).find(p=>p.noradId===config.noradId&&p.modulation===config.modulation&&p.framing===config.framing&&p.baud===config.baud&&p.decoderProtocol===config.decoderProtocol)?.satellite ?? ''} onChange={e=>{ const preset=Object.values(presets).find(p=>p.satellite===e.target.value); if(preset)setConfig({...preset,input:'iq-cf32',decodeMedia:true}); }}>
            <option value="">{tr('Choose satellite / custom','选择卫星／自定义')}</option>{Object.keys(presets).map(name=><option key={name}>{name}</option>)}</select></label>
          <strong>{config.noradId ? config.satellite+' · '+config.noradId+' · '+config.modulation+' / '+config.framing+' · '+config.baud+' Bd' : tr('Choose a satellite or preset','请选择卫星或预设')}</strong>
          <button onClick={()=>setTab('advanced')}>{tr('Edit decoder','解码器设置')}</button>
          <details><summary>{tr('Search satellite catalogue','搜索卫星目录')}</summary><SatelliteCatalogPicker available={Boolean(active)&&!busy} onSelect={loadProfile} purpose="telemetry"/></details>
        </div>
        <div className="replay-plot">{spectrum ? <ReplayWaterfall spectrum={spectrum} offset={autoTune&&selectedJobCurrent&&job?.appliedOffsetHz!==undefined?job.appliedOffsetHz:offset} bandwidth={bandwidth} track={track} conjugate={conjugate} samplePosition={selectedJobCurrent ? current : undefined} onTune={hz=>{setAutoTune(false);setOffset(hz);}}/> : <div className="replay-empty">{tr('Open a recording to display spectrum','打开录制后显示频谱')}</div>}</div>
        <div className="replay-tuning">
      <label><input type="checkbox" checked={autoTune&&!historical&&!track.length} disabled={!!historical||!!track.length} onChange={e=>setAutoTune(e.target.checked)}/>{tr('Automatic tuning','自动调谐')}</label>
      <label>{tr('Offset Hz','频移 Hz')} <input type="number" value={offset} onChange={e => {setAutoTune(false);setOffset(Number(e.target.value));}}/></label>
      <label>{tr('Bandwidth Hz (0 auto)','带宽 Hz（0 自动）')} <input type="number" min="0" value={bandwidth} onChange={e => setBandwidth(Number(e.target.value))}/></label>
      <label>{tr('Spectral AFC search ±Hz (0 off)','频谱 AFC 搜索 ±Hz（0 关闭）')} <input type="number" min="0" value={afcSearch} onChange={e => setAfcSearch(Number(e.target.value))}/></label>
      <button disabled={!info || busy} onClick={() => void run(async signal => {
        parseTrack();
        setSpectrum(await replayApi<ReplaySpectrum>('/spectrum', replayJson({ input, ...range(), fftSize: 1024, rows: 128 }, signal)));
      })}>{tr('Scan selected range','扫描选定区间')}</button>


        </div>
      </div>}
      {tab === 'results' && <div className="replay-results">
    <button disabled={busy} onClick={() => void run(async signal => setHistory((await replayApi<{jobs?: ReplayJob[]}>('/jobs', {signal})).jobs ?? []))}>{tr('History','历史任务')}</button>
    <select value={attempt} onChange={e => setAttempt(e.target.value)}><option value="">{tr('Select attempt','选择解码尝试')}</option>
      {job && !history.some(j => j.attemptId === job.attemptId) && <option value={job.attemptId}>{job.satellite} · {job.attemptId.slice(0,8)}</option>}
      {history.map(j => <option key={j.attemptId} value={j.attemptId}>{j.satellite} · {j.state} · {j.attemptId.slice(0,8)}</option>)}</select>

        <table className="replay-frame-table"><thead><tr><th>{tr('Time (s)','时间（秒）')}</th><th>{tr('Framing','帧协议')}</th><th>CRC</th><th>SNR (dB)</th><th>CFO (Hz)</th><th>{tr('Bytes','字节')}</th></tr></thead><tbody>
        {frames.map((f,i)=><tr key={i} onClick={()=>setSelected(f)}><td><button onClick={()=>setSelected(f)}>{f.recordingSeconds?.toFixed(2) ?? '—'}</button></td><td>{f.framing}</td><td>{f.crcValid===true?'OK':f.crcValid===false?'FAIL':'?'}</td><td>{f.snrDb?.toFixed(1)??'—'}</td><td>{f.cfoHz?.toFixed(1)??'—'}</td><td>{(f.hex?.length??0)/2}</td></tr>)}
        </tbody></table>
        {!frames.length && <p>{tr('Decoded frames appear here.','解码后的遥测帧将显示在这里。')}</p>}
        {selected && <div><p>{selected.capturedUtc || tr('UTC unknown','UTC 未知')} · {selected.note}</p>
        <table><tbody>{selected.fields?.map((f,i)=><tr key={i}><th>{f.name}</th><td>{f.value}</td></tr>)}</tbody></table><textarea readOnly rows={4} value={selected.hex??''}/>{Boolean(selected.aricaMessage)&&<pre>{JSON.stringify(selected.aricaMessage,null,2)}</pre>}</div>}
    <details open><summary>{tr('Products and exports','媒体与导出')}</summary>
      {products.map((p,i) => <div key={i}>{p.label ?? tr("Recovered media","恢复媒体")} {p.received ?? ""}{p.expected ? "/"+p.expected : ""} {p.complete ? "✓" : ""}
        {[p.file,p.contiguous,p.partial].filter((name): name is string => !!name).map(name => <a key={name} href={artifactUrl(attempt,name)} target="_blank" rel="noreferrer"> {name} </a>)}</div>)}
      {attempt && <><a href={artifactUrl(attempt,"attempt.json")}> attempt.json </a><a href={artifactUrl(attempt,'frames.jsonl')}> frames.jsonl </a><a href={artifactUrl(attempt,'products.jsonl')}> products.jsonl </a></>}
    </details>

      </div>}
      {tab === 'advanced' && <div className="panel replay-settings">
        <details open><summary>{tr('Recording format and metadata','录制格式与元数据')}</summary>
      <label>{tr('Format', '格式')} <select value={input.format} onChange={e => changeInput({ ...input, format: e.target.value })}>
        {['wave','real-if','sigmf','cf32','cs16','cu8'].map(v => <option key={v}>{v}</option>)}</select></label>
      {(pendingGroup || !['wave','real-if','sigmf'].includes(input.format)) && <><label>Fs <input type="number" value={input.sampleRate} onChange={e => changeInput({ ...input, sampleRate: Number(e.target.value) })}/></label>
      <label><input type="checkbox" checked={input.bigEndian} onChange={e => changeInput({ ...input, bigEndian: e.target.checked })}/> Big endian</label></>}
      <label>{tr('Recording metadata (.json / .sigmf-meta)', '录制元数据（.json / .sigmf-meta）')} <input type="file" accept=".json,.sigmf-meta" onChange={e => {
        const sidecar = e.target.files?.[0];
        if (sidecar) void sidecar.text().then(metadataJson => changeInput({ ...input, metadataJson })).catch(error => setError(String(error)));
      }}/></label>
      <label><input type="checkbox" checked={input.swapIq} onChange={e => changeInput({ ...input, swapIq: e.target.checked })}/> {tr('Swap IQ','交换 IQ')}</label>
      <button disabled={busy || (!pendingGroup && !input.recordingId && !input.stationRecording)} onClick={() => void run(inspect)}>{tr('Import / inspect', '导入／检查')}</button>
      {info && <small>{info.sampleRate} S/s · {info.sampleCount} complex samples</small>}
      <label>UTC <input placeholder="2026-12-09T00:00:00Z" value={utc} onChange={e => setUtc(e.target.value)}/></label>

        </details>
        <TelemetryProfileEditor config={config} onChange={setConfig} offline/>
        <label>{tr('AFC peak/noise threshold dB','AFC 峰值/噪声阈值 dB')} <input type="number" min="1" value={afcConfidence} onChange={e=>setAfcConfidence(Number(e.target.value))}/></label>
        <label><input type="checkbox" checked={conjugate} onChange={e=>setConjugate(e.target.checked)}/> {tr('Conjugate IQ','IQ 共轭')}</label>
        <ReplayCorrections rate={info?.sampleRate??input.sampleRate} carrier={config.downlinkHz} info={info} historical={historical} setHistorical={h=>{setHistorical(h);if(h)setOffset(0);}} track={track} setTrack={setTrack}/>

      </div>}
      {tab === 'tools' && <div className="panel replay-settings">
    <details><summary>{tr('Batch / parameter comparison', '批量解码／参数比较')}</summary>
      <label>{tr('Offset sweep (Hz, comma-separated)', '频偏扫描（Hz，逗号分隔）')} <input value={batchOffsets} onChange={e => setBatchOffsets(e.target.value)} placeholder="-800,0,800"/></label>
      <button disabled={!info || busy} onClick={() => void run(startBatch)}>{tr('Start grouped attempts','启动同组尝试')}</button>
      <button disabled={busy || (!attempt && !batchIds.length)} onClick={() => void run(compare)}>{tr('Compare attempts','比较解码结果')}</button>
      <table><thead><tr><th>{tr('Attempt','尝试')}</th><th>Hz</th><th>CRC OK</th><th>CRC FAIL</th><th>?</th><th>SNR dB</th><th>{tr('Products','产物')}</th></tr></thead>
        <tbody>{comparison.map(c => <tr key={c.job.attemptId}><td><button onClick={() => setAttempt(c.job.attemptId)}>{c.job.attemptId.slice(0,8)} · {c.job.state}</button></td>
          <td>{c.offsetHz ?? 0}</td><td>{c.verifiedCount ?? 0}</td><td>{c.failedCrcCount ?? 0}</td><td>{c.unverifiedCount ?? 0}</td><td>{c.meanVerifiedSnrDb?.toFixed(2) ?? '—'}</td><td>{c.productCount ?? 0}</td></tr>)}</tbody></table>
    </details>
        <ReplaySegmentList segments={segments} onChange={setSegments} addCurrent={addSegment} start={()=>void run(startSegments)} busy={busy} canAdd={!!info} chooseFiles={files=>void pickFiles(files,true).catch(error=>setError(String(error)))}/>
        <label><input type="checkbox" checked={autoRecover} onChange={e=>setAutoRecover(e.target.checked)}/>{tr('Automatically recover ARICA-2 images after file session','分段解码后自动联合恢复 ARICA-2 图像')}</label>
        <ReplayRecoveryList selected={aricaIds} onChange={setAricaIds} attempt={attempt} busy={busy} recover={()=>void run(recoverArica)}/>

      </div>}
    </div>
    <footer className="replay-status" role={error?'alert':'status'}>
      <span>{error || (busy ? detail : "") || (job ? job.state+' · '+(100*progress).toFixed(1)+'%'+(job.appliedOffsetHz!==undefined?' · '+job.appliedOffsetHz.toFixed(1)+' Hz ('+(job.tuningBasis??'')+')':'')+' · '+(job.detail??'') : detail || (hasSource ? info ? tr('Recording ready','录制就绪') : tr('Inspect recording','检查录制') : tr('Open a recording to begin','打开录制开始')))}</span>
      <button onClick={()=>setTab('results')}>{tr('Latest frames','最近帧')} {frames.filter(f=>f.crcValid===true).length} OK / {frames.filter(f=>f.crcValid===false).length} FAIL / {frames.filter(f=>f.crcValid==null).length} ?</button>
    </footer>
  </section>;
}
