import {useEffect,useState} from 'react';
import {artifactUrl,replayApi,replayJson,type ReplayJob,type ReplayResult} from './offlineReplayApi';
import {framePayloadStatus,ReplayFrameInspector} from './ReplayFrameInspector';

type Translate=(en:string,zh:string)=>string;
type Run=(action:(signal:AbortSignal)=>Promise<void>)=>Promise<void>;
type Page={lines?:string[];nextCursor?:string};

export function ReplayDerivedPanel({attempt,job,tr,busy,run}:{attempt:string;job?:ReplayJob;tr:Translate;busy:boolean;run:Run}){
  const [definition,setDefinition]=useState<File>();
  const [names,setNames]=useState<string[]>([]);
  const [name,setName]=useState('');
  const [rows,setRows]=useState<ReplayResult[]>([]);
  const [selected,setSelected]=useState<ReplayResult>();
  const [pinned,setPinned]=useState(false);
  const [cursors,setCursors]=useState<string[]>(['0']);
  const [next,setNext]=useState('0');
  const [status,setStatus]=useState('');
  const [format,setFormat]=useState('csv');
  const [exportName,setExportName]=useState('');
  useEffect(()=>{setNames([]);setName('');setRows([]);setSelected(undefined);setCursors(['0']);setNext('0');setStatus('');setExportName('');},[attempt]);
  const terminal=job?.attemptId===attempt&&['Completed','Cancelled','Failed','Interrupted'].includes(job.state);
  async function list(signal:AbortSignal){
    const reply=await replayApi<{names?:string[]}>('/jobs/'+encodeURIComponent(attempt)+'/derived',{signal});
    setNames(reply.names??[]);
  }
  async function read(stream:string,cursor:string,signal:AbortSignal){
    const result=await replayApi<Page>('/jobs/'+encodeURIComponent(attempt)+'/results?stream='+encodeURIComponent(stream)+'&cursor='+encodeURIComponent(cursor),{signal});
    setRows((result.lines??[]).map(line=>JSON.parse(line) as ReplayResult));
    setNext(result.nextCursor??cursor);setSelected(undefined);setPinned(false);
  }
  async function open(stream:string,signal:AbortSignal){
    setName(stream);setCursors(['0']);await read(stream,'0',signal);
  }
  async function reparse(signal:AbortSignal){
    const result=await replayApi<{name:string;frameCount?:string}>('/reparse',replayJson({attemptId:attempt,definitionJson:definition?await definition.text():''},signal));
    setStatus(tr('Reparsed frames','已重新解析帧')+': '+(result.frameCount??'0'));
    await list(signal);await open(result.name,signal);
  }
  async function exportFrames(signal:AbortSignal){
    const result=await replayApi<{name:string;written?:string;skipped?:string}>('/export',replayJson({attemptId:attempt,format,stream:name|| (format==='csv'?'frames':'raw-frames')},signal));
    setExportName(result.name);
    setStatus(tr('Exported / skipped frames','导出 / 跳过帧')+': '+(result.written??'0')+' / '+(result.skipped??'0'));
  }
  return <section className="replay-derived" aria-label={tr('Derived telemetry results','派生遥测结果')}>
    <h3>{tr('Historical payload interpretation','历史业务重解析')}</h3>
    <label>{tr('Optional telemetry definition','可选遥测协议定义')} <input type="file" accept=".json" disabled={busy} onChange={e=>setDefinition(e.target.files?.[0])}/></label>
    <button disabled={busy||!terminal} onClick={()=>void run(reparse)}>{tr('Reparse archived frames','重新解析历史帧')}</button>
    <button disabled={busy||!attempt} onClick={()=>void run(list)}>{tr('Refresh derived results','刷新派生结果')}</button>
    <select aria-label={tr('Derived result','派生结果')} disabled={busy} value={name} onChange={e=>{const value=e.target.value;if(value)void run(signal=>open(value,signal));else{setName('');setRows([]);setSelected(undefined);}}}><option value="">{tr('Select derived result','选择派生结果')}</option>{names.map(value=><option key={value}>{value}</option>)}</select>
    {name&&<a href={artifactUrl(attempt,name)} download={name}>{tr('Download JSONL','下载 JSONL')}</a>}
    <div><select aria-label={tr('Export format','导出格式')} value={format} onChange={e=>setFormat(e.target.value)}>{['csv','hex','kiss','pcap'].map(value=><option key={value} value={value}>{value.toUpperCase()}</option>)}</select>
      <button disabled={busy||!terminal} onClick={()=>void run(exportFrames)}>{tr('Export frame stream','导出帧流')}</button>
      {exportName&&<a href={artifactUrl(attempt,exportName)} download={exportName}>{tr('Download export','下载导出文件')}</a>}</div>
    {status&&<p role="status">{status}</p>}
    {name&&<><div><button disabled={busy||cursors.length<2} onClick={()=>void run(async signal=>{const prior=cursors.slice(0,-1);await read(name,prior[prior.length-1],signal);setCursors(prior);})}>{tr('Previous page','上一页')}</button>
      <span>{cursors.length}</span><button disabled={busy||next===cursors[cursors.length-1]} onClick={()=>void run(async signal=>{const page=next;await read(name,page,signal);setCursors(old=>[...old,page]);})}>{tr('Next page','下一页')}</button></div>
      <div className={selected?'replay-result-split has-inspector':'replay-result-split'}><div className="replay-frame-browser"><table className="replay-frame-table"><thead><tr><th>{tr('Time (s)','时间（秒）')}</th><th>{tr('Parser','解析器')}</th><th>{tr('Payload status','业务解析状态')}</th></tr></thead><tbody>{rows.map((frame,index)=><tr key={frame.frameIndex??index} onClick={()=>{if(!pinned)setSelected(frame);}}><td><button>{frame.recordingSeconds?.toFixed(3)??'—'}</button></td><td>{frame.parserId??'—'}</td><td>{framePayloadStatus(frame,tr)}</td></tr>)}</tbody></table></div>
        {selected&&<ReplayFrameInspector key={rows.indexOf(selected)} frame={selected} tr={tr} pinned={pinned} setPinned={setPinned} close={()=>{setSelected(undefined);setPinned(false);}}/>}</div>
    </>}
  </section>;
}
