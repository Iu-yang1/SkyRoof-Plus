import { useEffect, useState } from 'react';
import type { ReplayInput, ReplayInfo, ReplayJob, ReplayKnot } from './offlineReplayApi';
import { replayApi } from './offlineReplayApi';
import { useUiLanguage } from './ui-language';

export type HistoricalDoppler = {
  tleLine1:string; tleLine2:string; latitudeDegrees:number; longitudeDegrees:number; heightMetres:number;
  carrierHz:number; centerHz:number; alreadyDopplerCorrected:boolean; stepSeconds:number;
  centerTrack:{sampleIndex:number;centerHz:number}[];
};
export type Segment = {name:string; input:ReplayInput; info:ReplayInfo; continuousWithPrevious:boolean; startUtc:string; centerHz?:number; offsetHz?:number};
type CorrectionProps = {
  rate:number; carrier:number; info?:ReplayInfo; historical?:HistoricalDoppler;
  setHistorical:(h:HistoricalDoppler|undefined)=>void; track:ReplayKnot[]; setTrack:(t:ReplayKnot[])=>void;
};
export function newSegment(name:string,info:ReplayInfo,input:ReplayInput,utc=''):Segment {
  const metadata=info.metadataJson?JSON.parse(info.metadataJson) as {startUtc?:string;captures?:{centerHz?:number}[]}: {};
  const centers=[...new Set((metadata.captures??[]).map(c=>c.centerHz).filter((c):c is number=>typeof c==='number'))];
  return {name,info,input:info.input??input,continuousWithPrevious:false,startUtc:utc||metadata.startUtc||'',centerHz:centers.length===1?centers[0]:undefined};
}

function initialHistorical(carrier:number,info?:ReplayInfo):HistoricalDoppler {
  const metadata=info?.metadataJson?JSON.parse(info.metadataJson) as {captures?:{sampleStart:number;centerHz?:number}[]}: {};
  const centers=(metadata.captures??[]).filter(c=>typeof c.centerHz==='number').map(c=>({sampleIndex:c.sampleStart,centerHz:c.centerHz??0}));
  return {tleLine1:'',tleLine2:'',latitudeDegrees:0,longitudeDegrees:0,heightMetres:0,carrierHz:carrier,centerHz:centers[0]?.centerHz??0,alreadyDopplerCorrected:false,stepSeconds:1,centerTrack:centers};
}

export function ReplayCorrections({rate,carrier,info,historical,setHistorical,track,setTrack}:CorrectionProps) {
  const zh=useUiLanguage()==='zh-CN', tr=(en:string,cn:string)=>zh?cn:en;
  const h=historical??initialHistorical(carrier,info);
  function update(patch:Partial<HistoricalDoppler>) {setTrack([]);setHistorical({...h,...patch});}
  const fields: [keyof HistoricalDoppler,string,string,number][]=[
    ['latitudeDegrees','Latitude (deg)','纬度（度）',.000001],['longitudeDegrees','Longitude (deg)','经度（度）',.000001],
    ['heightMetres','Height (m)','海拔（米）',.1],['carrierHz','Carrier Hz','下行载频 Hz',1],
    ['centerHz','Recording center Hz','录制中心频率 Hz',1],['stepSeconds','Step (s)','轨迹间隔（秒）',.1]
  ];
  return <>
    <details><summary>{tr('Historical Doppler','历史多普勒')}</summary>
      <label><input type="checkbox" checked={!!historical} onChange={e=>{if(e.target.checked){setTrack([]);setHistorical(initialHistorical(carrier,info));}else setHistorical(undefined);}}/> {tr('Enable historical Doppler','启用历史多普勒')}</label>
      {historical&&<>
        <label><input type="checkbox" checked={h.alreadyDopplerCorrected} onChange={e=>update({alreadyDopplerCorrected:e.target.checked})}/> {tr('Recording already Doppler corrected','录制已进行多普勒补偿')}</label>
        <label>{tr('Import recorded TLE','导入历史 TLE')} <input type="file" accept=".tle,.txt" onChange={e=>{const f=e.target.files?.[0];if(f)void f.text().then(text=>{const lines=text.split(/\r?\n/);update({tleLine1:lines.find(l=>l.startsWith('1 '))??'',tleLine2:lines.find(l=>l.startsWith('2 '))??''});});}}/></label>
        <label>TLE 1 <input value={h.tleLine1} onChange={e=>update({tleLine1:e.target.value})}/></label>
        <label>TLE 2 <input value={h.tleLine2} onChange={e=>update({tleLine2:e.target.value})}/></label>
        <div className="replay-field-grid">{fields.map(([key,en,cn,step])=><label key={key}>{tr(en,cn)} <input type="number" step={step} value={Number(h[key])} onChange={e=>update({[key]:Number(e.target.value)})}/></label>)}</div>
        <details><summary>{tr('Recorded center trajectory','录制中心频率轨迹')}</summary>
          <table><thead><tr><th>{tr('Time (s)','时间（秒）')}</th><th>Hz</th><th/></tr></thead><tbody>{h.centerTrack.map((p,i)=><tr key={i}><td><input type="number" min="0" step=".001" value={p.sampleIndex/rate} onChange={e=>update({centerTrack:h.centerTrack.map((v,k)=>k===i?{...v,sampleIndex:Math.round(Number(e.target.value)*rate)}:v)})}/></td><td><input type="number" value={p.centerHz} onChange={e=>update({centerTrack:h.centerTrack.map((v,k)=>k===i?{...v,centerHz:Number(e.target.value)}:v)})}/></td><td><button onClick={()=>update({centerTrack:h.centerTrack.filter((_,k)=>k!==i)})}>{tr('Remove','删除')}</button></td></tr>)}</tbody></table>
          <button onClick={()=>update({centerTrack:[...h.centerTrack,{sampleIndex:(h.centerTrack.at(-1)?.sampleIndex??-rate)+rate,centerHz:h.centerHz}]})}>{tr('Add point','添加轨迹点')}</button>
          <button onClick={()=>update({centerTrack:[]})}>{tr('Use fixed center','使用固定中心频率')}</button>
        </details>
      </>}
    </details>
    <details><summary>{tr('Manual frequency trajectory','手动频率轨迹')}</summary>
      <table><thead><tr><th>{tr('Time (s)','时间（秒）')}</th><th>{tr('Offset Hz','频偏 Hz')}</th><th/></tr></thead><tbody>{track.map((p,i)=><tr key={i}><td><input type="number" min="0" step=".001" value={p.sampleIndex/rate} onChange={e=>setTrack(track.map((v,k)=>k===i?{...v,sampleIndex:Math.round(Number(e.target.value)*rate)}:v))}/></td><td><input type="number" value={p.offsetHz} onChange={e=>setTrack(track.map((v,k)=>k===i?{...v,offsetHz:Number(e.target.value)}:v))}/></td><td><button onClick={()=>setTrack(track.filter((_,k)=>k!==i))}>{tr('Remove','删除')}</button></td></tr>)}</tbody></table>
      <button onClick={()=>{setHistorical(undefined);setTrack([...track,{sampleIndex:(track.at(-1)?.sampleIndex??-rate)+rate,offsetHz:0}]);}}>{tr('Add point','添加轨迹点')}</button>
      <button onClick={()=>setTrack([])}>{tr('Clear','清空')}</button>
    </details>
  </>;
}

export function ReplaySegmentList({segments,onChange,addCurrent,start,busy,canAdd,chooseFiles}:{
  segments:Segment[];onChange:(s:Segment[])=>void;addCurrent:()=>void;start:()=>void;busy:boolean;canAdd:boolean;
  chooseFiles:(f:FileList|null)=>void;
}) {
  const zh=useUiLanguage()==='zh-CN',tr=(en:string,cn:string)=>zh?cn:en;
  function update(i:number,patch:Partial<Segment>){onChange(segments.map((s,k)=>k===i?{...s,...patch}:s));}
  function move(i:number,delta:number){const next=[...segments],j=i+delta;if(j<0||j>=next.length)return;[next[i],next[j]]=[next[j],next[i]];onChange(next);}
  return <details open><summary>{tr('Segmented recording session','多分段录制会话')} ({segments.length})</summary>
    <label>{tr('Add recording files','添加录制文件')} <input type="file" multiple disabled={busy} accept=".wav,.rf64,.sigmf-data,.sigmf-meta,.json,.iq,.cf32,.cs16,.cu8,.raw,.bin" onChange={e=>chooseFiles(e.target.files)}/></label>
    <button disabled={!canAdd||busy} onClick={addCurrent}>{tr('Add inspected recording','添加已检查录制')}</button>
    {segments.map((s,i)=><div className="replay-segment" key={s.input.recordingId+':'+i}>
      <strong>{i+1}. {s.name}</strong><small>{s.info.sampleRate} S/s · {(Number(s.info.sampleCount)/s.info.sampleRate).toFixed(1)} s</small>
      <label><input type="checkbox" checked={i>0&&s.continuousWithPrevious} disabled={i===0||busy} onChange={e=>update(i,{continuousWithPrevious:e.target.checked})}/>{tr('Phase-continuous with previous','与上一录制相位连续')}</label>
      <details><summary>{tr('Segment metadata','分段元数据')}</summary>
        <label>UTC <input value={s.startUtc} onChange={e=>update(i,{startUtc:e.target.value})}/></label>
        <label>{tr('Center Hz','中心频率 Hz')} <input type="number" value={s.centerHz??''} onChange={e=>update(i,{centerHz:e.target.value===''?undefined:Number(e.target.value)})}/></label>
        <label>{tr('Offset Hz','频偏 Hz')} <input type="number" value={s.offsetHz??''} onChange={e=>update(i,{offsetHz:e.target.value===''?undefined:Number(e.target.value)})}/></label>
      </details>
      <div className="replay-actions"><button disabled={i===0||busy} onClick={()=>move(i,-1)}>{tr('Move up','上移')}</button><button disabled={i===segments.length-1||busy} onClick={()=>move(i,1)}>{tr('Move down','下移')}</button><button disabled={busy} onClick={()=>onChange(segments.filter((_,k)=>k!==i))}>{tr('Remove','删除')}</button></div>
    </div>)}
    <small>{tr('Unknown boundaries are independent attempts; no samples are invented.','未知连续性的文件作为独立任务，不补造样本。')}</small>
    <button disabled={!segments.length||busy} onClick={start}>{tr('Start segment session','启动分段会话')}</button>
  </details>;
}

export function ReplayRecoveryList({selected,onChange,attempt,busy,recover}:{
  selected:string[];onChange:(s:string[])=>void;attempt:string;busy:boolean;recover:()=>void;
}) {
  const zh=useUiLanguage()==='zh-CN',tr=(en:string,cn:string)=>zh?cn:en;
  const [jobs,setJobs]=useState<ReplayJob[]>([]),[error,setError]=useState('');
  async function refresh(signal?:AbortSignal){
    try {const result=await replayApi<{jobs?:ReplayJob[]}>('/jobs',{signal});setJobs((result.jobs??[]).filter(j=>j.state==='Completed'&&j.satellite?.toUpperCase()==='ARICA-2'));}
    catch(e){if(!signal?.aborted)setError(String(e));}
  }
  useEffect(()=>{const c=new AbortController();void refresh(c.signal);return()=>c.abort();},[]);
  return <details open><summary>{tr('ARICA-2 joint recovery','ARICA-2 联合恢复')}</summary>
    <button disabled={busy} onClick={()=>void refresh()}>{tr('Refresh completed recordings','刷新已完成录制')}</button>
    {jobs.map((j,i)=><label key={j.attemptId}><input type="checkbox" checked={selected.includes(j.attemptId)} onChange={e=>onChange(e.target.checked?[...selected,j.attemptId]:selected.filter(id=>id!==j.attemptId))}/>{j.satellite} · {j.startedUtc??'#'+(i+1)} · {(Number(j.endSample??0)/j.sampleRate).toFixed(1)} s {j.attemptId===attempt?'✓':''}</label>)}
    {!jobs.length&&<small>{tr('Decode ARICA-2 recordings first.','请先完成 ARICA-2 录制解码。')}</small>}
    {error&&<p role="alert">{error}</p>}
    <button disabled={!selected.length||busy} onClick={recover}>{tr('Recover images','联合恢复图像')}</button>
  </details>;
}
