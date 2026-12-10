import { useEffect, useState } from 'react';
import { useReplaySpectrumStream } from './useReplaySpectrumStream';
import type { useReplayWorkbench } from './useReplayWorkbench';
import { type CatalogSelection, catalogTelemetryDescription } from './SatelliteCatalogPicker';
import { TelemetryProfileEditor } from './TelemetryProfileEditor';
import { stationApi } from './stationApi';
import { artifactUrl,replayApi,replayJson,type ReplayJob,type ReplaySpectrum } from './offlineReplayApi';
import { presets,initialInput } from './useReplayRecording';
import { exportMergedReplayFrames } from './replayFrameMerge';
import { ReplayResultPlots } from './ReplayResultPlots';
import { ReplayFrameInspector } from './ReplayFrameInspector';
import { ReplayWaterfall } from './ReplayWaterfall';
import { ReplayCorrections,ReplaySegmentList,ReplayRecoveryList } from './ReplayAdvancedControls';
type ReplayWorkbench=ReturnType<typeof useReplayWorkbench>;

export function ReplaySource({input,file,stationFiles,setStationFiles,info,segments,setSegments,changeInput,resetRecording,pickFiles,inspectSource,setFile,tr,busy,setError,duration,run}: Pick<ReplayWorkbench, 'input'|'file'|'stationFiles'|'setStationFiles'|'info'|'segments'|'setSegments'|'changeInput'|'resetRecording'|'pickFiles'|'inspectSource'|'setFile'|'tr'|'busy'|'setError'|'duration'|'run'>) {
  return <div className="replay-source">
      <input disabled={busy} aria-label={tr("Open IQ recording","打开 IQ 录制")} type="file" multiple accept=".wav,.rf64,.sigmf-data,.sigmf-meta,.json,.iq,.cf32,.cs16,.cu8,.raw,.bin" onChange={e => void pickFiles(e.target.files).catch(error=>setError(String(error)))}/>
      <button disabled={busy} onClick={() => void run(async () => {
        const result = await stationApi<{ files?: {name:string;finalized?:boolean}[] }>('recording/list', { limit: 100, beforeName: '' });
        setStationFiles((result.files ?? []).filter(f => f.finalized));
      })}>{tr('Station recordings', '台站录制库')}</button>
      <select disabled={busy} value={input.stationRecording} onChange={e => { const name = e.target.value; setFile(undefined); setSegments([]); resetRecording(); const next = {...initialInput, stationRecording: name, format: /\.if\.wav$/i.test(name) ? "real-if" : "wave"}; changeInput(next); if (name) void run(signal => inspectSource(next, undefined, signal, true)); }}>
        <option value="">{tr('Uploaded file', '上传文件')}</option>{stationFiles.map(f => <option key={f.name}>{f.name}</option>)}
      </select>

      <span className="replay-source-info">{segments.length ? segments.length+' '+tr('recordings','份录制') : file?.name ?? input.stationRecording ?? ''}{info && <> · {info.sampleRate.toLocaleString()} S/s · {duration.toFixed(1)} s</>}</span>
    </div>;
}

export function ReplayTransport({config,info,segments,running,first,setFirst,end,setEnd,speed,setSpeed,tr,job,busy,operation,current,progress,canPause,canResume,canStop,groupDuration,groupConsumed,transportJobs,duration,selectedJobCurrent,run,start,control,canJump,jumpTarget,setJumpTarget,jump}: Pick<ReplayWorkbench, 'config'|'info'|'segments'|'running'|'first'|'setFirst'|'end'|'setEnd'|'speed'|'setSpeed'|'tr'|'job'|'busy'|'operation'|'current'|'progress'|'canPause'|'canResume'|'canStop'|'groupDuration'|'groupConsumed'|'transportJobs'|'duration'|'selectedJobCurrent'|'run'|'start'|'control'|'canJump'|'jumpTarget'|'setJumpTarget'|'jump'>) {
  const seekDuration=canJump&&job?.sampleRate?Number(job.endSample??0)/job.sampleRate:duration;
  return <div className="replay-transport">
      <div className="replay-actions">
        <button className="replay-primary" disabled={!info || busy || running || config.noradId <= 0} onClick={() => void run(start)}>{tr('Start decoding','开始解码')}</button>
        <button disabled={!canPause} onClick={() => void control('pause')}>{tr('Pause','暂停')}</button>
        <button disabled={!canResume} onClick={() => void control('resume')}>{tr('Resume','恢复')}</button>
        <button disabled={!canStop} onClick={() => void control('stop')}>{tr('Stop','停止')}</button>
        <button disabled={busy||!canJump||jumpTarget===undefined} onClick={()=>void run(jump)}>{tr('Jump playback','跳转播放')}</button>
        {jumpTarget!==undefined&&canJump&&<span>{tr('Jump target','跳转目标')}: {jumpTarget.toFixed(3)} s</span>}
        {busy && <button onClick={() => operation.current?.abort()}>{tr('Cancel operation','取消操作')}</button>}
        <label>{tr('Next run speed','下次解码速度')} <select value={speed} onChange={e => setSpeed(Number(e.target.value))}>{[0,1,2,4,8].map(v => <option key={v} value={v}>{v ? v+'×' : 'MAX'}</option>)}</select></label>
        <progress max={1} value={progress}/><span>{transportJobs.length>1?groupConsumed.toFixed(1):selectedJobCurrent && job?.sampleRate ? (current/job.sampleRate).toFixed(1) : first.toFixed(1)} / {(transportJobs.length>1?groupDuration:duration).toFixed(1)} s {transportJobs.length>1&&`(${transportJobs.length} files)`}</span>
      </div>
      {(!segments.length||canJump) ? <div className="replay-range">
        <details className="replay-selection"><summary>{tr('Selected interval','解码区间')}</summary><label>{tr('Decode from (s)','解码起点（秒）')} <input type="number" min="0" max={duration} step=".1" value={first} disabled={running} onChange={e => setFirst(Number(e.target.value))}/></label>

        <label>{tr('End (s)','终点（秒）')} <input type="number" min="0" step=".1" value={end} disabled={running} onChange={e => setEnd(Number(e.target.value))}/></label>
        <button disabled={!info || running} onClick={() => {setFirst(0);setEnd(duration);}}>{tr('Whole recording','整段录制')}</button></details>
        <input aria-label={tr('Decode start position','解码起点位置')} type="range" min={0} max={Math.max(.001,seekDuration)} step={.01} value={canJump&&jumpTarget!==undefined?jumpTarget:running && job?.sampleRate && (selectedJobCurrent||canJump) ? current/job.sampleRate : first} disabled={(!info&&!canJump) || busy || running&&!canJump} onChange={e => {const value=Math.min(Number(e.target.value), Math.max(0,seekDuration-1/(job?.sampleRate??info?.sampleRate??48000))); if(canJump){setJumpTarget(Math.min(value,Math.max(0,(Number(job?.endSample??0)-1)/(job?.sampleRate??48000))));return;} setFirst(value); if(value>=end)setEnd(duration);}}/>
      </div> : <small>{tr('Playback uses the whole selected file queue.','播放整个已选文件队列。')} · {segments.length} {tr('recordings','份录制')}</small>}
    </div>;
}

export function ReplaySignal({config,setConfig,input,info,offset,setOffset,afcSearch,setAfcSearch,bandwidth,setBandwidth,conjugate,historical,autoTune,setAutoTune,track,spectrum,setSpectrum,loadProfile,active,tr,setTab,job,busy,current,selectedJobCurrent,run,range,parseTrack}: Pick<ReplayWorkbench, 'config'|'setConfig'|'input'|'info'|'offset'|'setOffset'|'afcSearch'|'setAfcSearch'|'bandwidth'|'setBandwidth'|'conjugate'|'historical'|'autoTune'|'setAutoTune'|'track'|'spectrum'|'setSpectrum'|'loadProfile'|'active'|'tr'|'setTab'|'job'|'busy'|'current'|'selectedJobCurrent'|'run'|'range'|'parseTrack'>) {
  const [follow,setFollow]=useState(true);
  const [catalogPresets,setCatalogPresets]=useState<CatalogSelection[]>([]);
  const [catalogStatus,setCatalogStatus]=useState('');
  const [reloadCatalog,setReloadCatalog]=useState(0);
  useEffect(()=>{if(job?.attemptId)setFollow(true);},[job?.attemptId]);
  useEffect(()=>{
    if(!active)return;
    const abort=new AbortController();
    fetch('/api/v1/catalog/satellites?q='+encodeURIComponent('@telemetry'),{credentials:'include',signal:abort.signal})
      .then(r=>{if(!r.ok)throw new Error('Catalog HTTP '+r.status);return r.json() as Promise<CatalogSelection['satellite'][]>;})
      .then(sats=>{if(!abort.signal.aborted){setCatalogPresets(sats.flatMap(satellite=>satellite.transmitters.filter(t=>t.telemetry).map(transmitter=>({satellite,transmitter}))));setCatalogStatus('');}})
      .catch(e=>{if(!abort.signal.aborted)setCatalogStatus(String(e));});
    return()=>abort.abort();
  },[active,reloadCatalog]);
  const [satelliteChoice,setSatelliteChoice]=useState('');
  const satellites=new Map<number,string>();
  for(const p of Object.values(presets))satellites.set(p.noradId,p.satellite);
  for(const c of catalogPresets)if(!satellites.has(c.satellite.norad))satellites.set(c.satellite.norad,c.satellite.name);
  const satelliteId=config.noradId>0?String(config.noradId):satelliteChoice;
  const choices=catalogPresets.filter(c=>String(c.satellite.norad)===satelliteId);
  const fallback=Object.values(presets).find(p=>String(p.noradId)===satelliteId);
  const catalogKey=(c:CatalogSelection)=>c.satellite.satelliteId+':'+c.transmitter.id;
  const selectedCatalog=choices.find(c=>c.satellite.norad===config.noradId&&catalogTelemetryDescription(c.transmitter)===config.transmitter&&c.transmitter.link.downlinkLowHz===config.downlinkHz&&c.transmitter.telemetry?.framing===config.framing&&c.transmitter.telemetry?.baud===config.baud);
  function chooseSatellite(id:string){
    setSatelliteChoice(id);
    const list=catalogPresets.filter(c=>String(c.satellite.norad)===id);
    const builtIn=Object.values(presets).find(p=>String(p.noradId)===id);
    if(list.length===1)loadProfile(list[0]);
    else if(!list.length&&builtIn)setConfig({...builtIn,input:'iq-cf32',decodeMedia:true});
    else setConfig({...config,noradId:0,satellite:'',transmitter:''});
  }
  const {preview,previewError}=useReplaySpectrumStream(job,follow&&Boolean(active)&&Boolean(selectedJobCurrent));
  const displayed=preview??spectrum;
  return <div className="replay-signal">
        <div className="replay-profile">
          <label>{tr('Satellite','卫星')} <select aria-label={tr('Satellite','卫星')} disabled={busy} value={satelliteId} onChange={e=>chooseSatellite(e.target.value)}>
            <option value="">{tr('Choose satellite / custom','选择卫星／自定义')}</option>{[...satellites].sort((a,b)=>a[1].localeCompare(b[1])).map(([id,name])=><option key={id} value={id}>{name} · {id}</option>)}</select></label>
          <label>{tr('Telemetry transmitter','遥测转发器')} <select aria-label={tr('Telemetry transmitter','遥测转发器')} disabled={busy||!satelliteId} value={selectedCatalog?catalogKey(selectedCatalog):config.noradId>0&&fallback&&!choices.length?'builtin':''} onChange={e=>{const entry=choices.find(c=>catalogKey(c)===e.target.value);if(entry)loadProfile(entry);else if(e.target.value==='builtin'&&fallback)setConfig({...fallback,input:'iq-cf32',decodeMedia:true});}}>
            <option value="">{tr('Select transmitter','选择转发器')}</option>{choices.map(c=><option key={catalogKey(c)} value={catalogKey(c)}>{catalogTelemetryDescription(c.transmitter)} · {(c.transmitter.link.downlinkLowHz/1e6).toFixed(5)} MHz · {c.transmitter.telemetry?.modulation}/{c.transmitter.telemetry?.framing} {c.transmitter.telemetry?.baud} Bd</option>)}{!choices.length&&fallback&&<option value="builtin">{fallback.modulation} / {fallback.framing} {fallback.baud} Bd</option>}</select></label>
          <small>{satellites.size} {tr('satellites','颗卫星')} · {catalogPresets.length} {tr('catalog decoder profiles','目录解码预设')} {catalogStatus&&<span role="status">{catalogStatus}</span>} <button disabled={busy} onClick={()=>setReloadCatalog(n=>n+1)}>{tr('Refresh presets','刷新预设')}</button></small>
          <strong>{config.noradId ? config.satellite+' · '+config.noradId+' · '+config.modulation+' / '+config.framing+' · '+config.baud+' Bd' : tr('Choose a satellite or preset','请选择卫星或预设')}</strong>
          <button onClick={()=>setTab('advanced')}>{tr('Edit decoder','解码器设置')}</button>

        </div>
        <div className="replay-view-mode"><label><input type="checkbox" checked={follow} onChange={e=>setFollow(e.target.checked)}/>{tr('Follow playback','跟随播放')}</label>{previewError&&<small role="status">{tr('Playback spectrum unavailable','播放频谱暂不可用')}</small>}</div>
        <div className="replay-plot">{displayed ? <ReplayWaterfall spectrum={displayed} playback={!!preview} offset={autoTune&&selectedJobCurrent&&job?.appliedOffsetHz!==undefined?job.appliedOffsetHz:offset} bandwidth={bandwidth} track={track} conjugate={conjugate} samplePosition={selectedJobCurrent ? current : undefined} onTune={hz=>{setAutoTune(false);setOffset(hz);}}/> : <div className="replay-empty">{tr('Open a recording to display spectrum','打开录制后显示频谱')}</div>}</div>
        <div className="replay-tuning">
      <label><input type="checkbox" checked={autoTune&&!historical&&!track.length} disabled={!!historical||!!track.length} onChange={e=>setAutoTune(e.target.checked)}/>{tr('Automatic tuning','自动调谐')}</label>
      <label>{tr('Offset Hz','频移 Hz')} <input type="number" value={offset} onChange={e => {setAutoTune(false);setOffset(Number(e.target.value));}}/></label>
      <label>{tr('Bandwidth Hz (0 auto)','带宽 Hz（0 自动）')} <input type="number" min="0" value={bandwidth} onChange={e => setBandwidth(Number(e.target.value))}/></label>
      <label>{tr('Spectral AFC search ±Hz (0 off)','频谱 AFC 搜索 ±Hz（0 关闭）')} <input type="number" min="0" value={afcSearch} onChange={e => setAfcSearch(Number(e.target.value))}/></label>
      <button disabled={!info || busy} onClick={() => void run(async signal => {
        parseTrack();
        setSpectrum(await replayApi<ReplaySpectrum>('/spectrum', replayJson({ input, ...range(), fftSize: 1024, rows: 128 }, signal)));
        setFollow(false);
      })}>{tr('Scan selected range','扫描选定区间')}</button>


        </div>
      </div>;
}

export function ReplayResults({tr,job,attempt,setAttempt,history,setHistory,frames,framePages,frameCounts,readFramePage,products,selected,setSelected,busy,run}: Pick<ReplayWorkbench, 'tr'|'job'|'attempt'|'setAttempt'|'history'|'setHistory'|'frames'|'framePages'|'frameCounts'|'readFramePage'|'products'|'selected'|'setSelected'|'busy'|'run'>) {
  const [pinned,setPinned]=useState(false);
  const [olderPage,setOlderPage]=useState<number>();
  const [olderFrames,setOlderFrames]=useState<typeof frames>([]);
  const pages=Math.max(1,framePages.length);
  const page=Math.min(olderPage??pages-1,pages-1);
  const total=frameCounts.verified+frameCounts.failed+frameCounts.unverified;
  useEffect(()=>{setPinned(false);setOlderPage(undefined);setOlderFrames([]);},[attempt]);
  const displayed=olderPage===undefined?frames:olderFrames;
  function showPage(index:number){
    if(index>=pages-1){setOlderPage(undefined);setOlderFrames([]);return;}
    const entry=framePages[index];if(!entry)return;
    void run(async signal=>{const rows=await readFramePage(entry,signal);setOlderFrames(rows);setOlderPage(index);});
  }
  return <div className="replay-results">
    <div className="replay-result-header">
    <button disabled={busy} onClick={() => void run(async signal => setHistory((await replayApi<{jobs?: ReplayJob[]}>('/jobs', {signal})).jobs ?? []))}>{tr('History','历史任务')}</button>
    <select value={attempt} onChange={e => setAttempt(e.target.value)}><option value="">{tr('Select attempt','选择解码尝试')}</option>
      {job && !history.some(j => j.attemptId === job.attemptId) && <option value={job.attemptId}>{job.satellite} · {job.attemptId.slice(0,8)}</option>}
      {history.map(j => <option key={j.attemptId} value={j.attemptId}>{j.satellite} · {j.state} · {j.attemptId.slice(0,8)}</option>)}</select>
      <span>{total.toLocaleString()} {tr('frames','帧')}</span>
      <button disabled={busy||page===0} onClick={()=>showPage(page-1)}>{tr('Previous page','上一页')}</button>
      <span>{page+1} / {pages}</span>
      <button disabled={busy||page>=pages-1} onClick={()=>showPage(page+1)}>{tr('Next page','下一页')}</button>
      <button disabled={olderPage===undefined} onClick={()=>showPage(pages-1)}>{tr('Latest','最新')}</button>
    </div>
    <div className={selected?'replay-result-split has-inspector':'replay-result-split'}>
      <div className="replay-frame-browser">
        <table className="replay-frame-table"><thead><tr><th>{tr('Time (s)','时间（秒）')}</th><th>{tr('Framing','帧协议')}</th><th>CRC</th><th>SNR (dB)</th><th>CFO (Hz)</th><th>{tr('Bytes','字节')}</th></tr></thead><tbody>
        {displayed.map((f,i)=><tr key={f.frameIndex??page*100+i} aria-selected={selected===f} onClick={()=>{if(!pinned)setSelected(f);}}><td><button onClick={()=>{if(!pinned)setSelected(f);}}>{f.recordingSeconds?.toFixed(2) ?? '—'}</button></td><td>{f.framing}</td><td>{f.crcValid===true?'OK':f.crcValid===false?'FAIL':'?'}</td><td>{f.snrDb?.toFixed(1)??'—'}</td><td>{f.cfoHz?.toFixed(1)??'—'}</td><td>{(f.hex?.length??0)/2}</td></tr>)}
        </tbody></table>
        {!frames.length && <p>{tr('Decoded frames appear here.','解码后的遥测帧将显示在这里。')}</p>}
        <details><summary>{tr('Data trends','数据趋势')}</summary><ReplayResultPlots frames={displayed} tr={tr}/></details>
      </div>
      {selected&&<ReplayFrameInspector key={selected.frameIndex??selected.recordingSeconds??selected.hex} frame={selected} tr={tr} pinned={pinned} setPinned={setPinned} close={()=>{setPinned(false);setSelected(undefined);}}/>}
    </div>
    <details open><summary>{tr('Products and exports','媒体与导出')}</summary>
      {products.map((p,i) => <div key={i}>{p.label ?? tr("Recovered media","恢复媒体")} {p.received ?? ""}{p.expected ? "/"+p.expected : ""} {p.complete ? "✓" : ""}
        {[p.file,p.contiguous,p.partial].filter((name): name is string => !!name).map(name => <div key={name}><a href={artifactUrl(attempt,name)} target="_blank" rel="noreferrer">{name}</a>{/\.(png|jpe?g)$/i.test(name)&&<img src={artifactUrl(attempt,name)} alt={name} loading="lazy" style={{display:'block',maxWidth:'100%',maxHeight:360,objectFit:'contain'}}/>}{/\.wav$/i.test(name)&&<audio controls preload="none" src={artifactUrl(attempt,name)}/>}</div>)}</div>)}
      {attempt && <><a href={artifactUrl(attempt,"attempt.json")}> attempt.json </a><a href={artifactUrl(attempt,'frames.jsonl')}> frames.jsonl </a><a href={artifactUrl(attempt,'products.jsonl')}> products.jsonl </a>{frames.some(f=>f.frameIndex !== undefined) && <a href={artifactUrl(attempt,'raw-frames.jsonl')}> raw-frames.jsonl </a>}</>}
    </details>

      </div>;
}

export function ReplaySettings({pendingGroup,config,setConfig,input,info,setOffset,afcConfidence,setAfcConfidence,conjugate,setConjugate,utc,setUtc,historical,setHistorical,track,setTrack,changeInput,inspect,tr,busy,setError,run}: Pick<ReplayWorkbench, 'pendingGroup'|'config'|'setConfig'|'input'|'info'|'setOffset'|'afcConfidence'|'setAfcConfidence'|'conjugate'|'setConjugate'|'utc'|'setUtc'|'historical'|'setHistorical'|'track'|'setTrack'|'changeInput'|'inspect'|'tr'|'busy'|'setError'|'run'>) {
  return <div className="panel replay-settings">
        <details open><summary>{tr('Recording format and metadata','录制格式与元数据')}</summary>
      <label>{tr('Format', '格式')} <select aria-label={tr('Format', '格式')} value={input.format} onChange={e => changeInput({ ...input, format: e.target.value })}>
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

      </div>;
}

export function ReplayTools({info,segments,setSegments,pickFiles,tr,attempt,setAttempt,batchOffsets,setBatchOffsets,batchIds,aricaIds,setAricaIds,autoRecover,setAutoRecover,comparison,busy,setError,run,startBatch,compare,startSegments,addSegment,recoverArica}: Pick<ReplayWorkbench, 'info'|'segments'|'setSegments'|'pickFiles'|'tr'|'attempt'|'setAttempt'|'batchOffsets'|'setBatchOffsets'|'batchIds'|'aricaIds'|'setAricaIds'|'autoRecover'|'setAutoRecover'|'comparison'|'busy'|'setError'|'run'|'startBatch'|'compare'|'startSegments'|'addSegment'|'recoverArica'>) {
  return <div className="panel replay-settings">
    <details><summary>{tr('Batch / parameter comparison', '批量解码／参数比较')}</summary>
      <label>{tr('Offset sweep (Hz, comma-separated)', '频偏扫描（Hz，逗号分隔）')} <input value={batchOffsets} onChange={e => setBatchOffsets(e.target.value)} placeholder="-800,0,800"/></label>
      <button disabled={!info || busy} onClick={() => void run(startBatch)}>{tr('Start grouped attempts','启动同组尝试')}</button>
      <button disabled={busy || (!attempt && !batchIds.length)} onClick={() => void run(compare)}>{tr('Compare attempts','比较解码结果')}</button>
      <button disabled={busy || (!attempt && !batchIds.length)} onClick={()=>void run(signal=>exportMergedReplayFrames(batchIds.length?batchIds:[attempt],signal))}>{tr('Export merged verified frames','导出合并后的校验有效帧')}</button>
      <table><thead><tr><th>{tr('Attempt','尝试')}</th><th>Hz</th><th>CRC OK</th><th>CRC FAIL</th><th>?</th><th>SNR dB</th><th>{tr('Products','产物')}</th></tr></thead>
        <tbody>{comparison.map(c => <tr key={c.job.attemptId}><td><button onClick={() => setAttempt(c.job.attemptId)}>{c.job.attemptId.slice(0,8)} · {c.job.state}</button></td>
          <td>{c.offsetHz ?? 0}</td><td>{c.verifiedCount ?? 0}</td><td>{c.failedCrcCount ?? 0}</td><td>{c.unverifiedCount ?? 0}</td><td>{c.meanVerifiedSnrDb?.toFixed(2) ?? '—'}</td><td>{c.productCount ?? 0}</td></tr>)}</tbody></table>
    </details>
        <ReplaySegmentList segments={segments} onChange={setSegments} addCurrent={addSegment} start={()=>void run(startSegments)} busy={busy} canAdd={!!info} chooseFiles={files=>void pickFiles(files,true).catch(error=>setError(String(error)))}/>
        <label><input type="checkbox" checked={autoRecover} onChange={e=>setAutoRecover(e.target.checked)}/>{tr('Automatically recover ARICA-2 images after file session','分段解码后自动联合恢复 ARICA-2 图像')}</label>
        <ReplayRecoveryList selected={aricaIds} onChange={setAricaIds} attempt={attempt} busy={busy} recover={()=>void run(recoverArica)}/>

      </div>;
}
