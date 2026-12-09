import {useState} from 'react';
import type {ReplayResult} from './offlineReplayApi';

type Translate=(en:string,zh:string)=>string;
export function framePayloadStatus(frame:ReplayResult,tr:Translate){
  if(frame.crcValid===false)return tr('CRC failed','CRC 失败');
  switch(frame.payloadStatus){
    case 'parser-error':return tr('Parser error','解析异常');
    case 'header-only':return tr('Header only','仅识别协议头');
    case 'unknown-packet':return tr('Unknown packet type','未知数据包类型');
    case 'unparsed':return tr('Unparsed — raw frame retained','业务未解析 — 已保留原始帧');
    default:return frame.fields?.length?tr('Fields available','存在已解析字段'):tr('Unparsed — raw frame retained','业务未解析 — 已保留原始帧');
  }
}
function bytes(hex:string){
  if(!/^(?:[0-9a-f]{2})*$/i.test(hex))throw new Error('Invalid frame HEX.');
  return Uint8Array.from(hex.match(/../g)??[],v=>Number.parseInt(v,16));
}
function dump(hex:string){
  const data=bytes(hex),rows:string[]=[];
  for(let i=0;i<data.length;i+=16){
    const part=Array.from(data.slice(i,i+16));
    rows.push(i.toString(16).padStart(4,'0').toUpperCase()+'  '+part.map(v=>v.toString(16).padStart(2,'0').toUpperCase()).join(' ').padEnd(47)+'  '+part.map(v=>v>=32&&v<127?String.fromCharCode(v):'.').join(''));
  }
  return rows.join('\n');
}
function saveBytes(hex:string){
  const url=URL.createObjectURL(new Blob([new Uint8Array(bytes(hex)).buffer],{type:'application/octet-stream'}));
  const a=document.createElement('a');a.href=url;a.download='frame.bin';a.click();
  setTimeout(()=>URL.revokeObjectURL(url),1000);
}
export function ReplayFrameInspector({frame,tr,pinned,setPinned,close}:{frame:ReplayResult;tr:Translate;pinned:boolean;setPinned:(v:boolean)=>void;close:()=>void}){
  const [tab,setTab]=useState(frame.crcValid!==false&&frame.fields?.length&& !['unknown-packet','header-only','parser-error','unparsed','crc-failed'].includes(frame.payloadStatus??'')?'fields':'raw');
  const [message,setMessage]=useState('');
  const hex=frame.hex??'';
  return <aside className="replay-inspector" aria-label={tr('Frame details','遥测帧详情')}>
    <header><strong>{tr('Frame details','遥测帧详情')}</strong><label><input type="checkbox" checked={pinned} onChange={e=>setPinned(e.target.checked)}/>{tr('Pin frame','固定当前帧')}</label><button onClick={close}>{tr('Close','关闭')}</button></header>
    <small>{frame.capturedUtc??tr('UTC unknown','UTC 未知')} · {framePayloadStatus(frame,tr)}</small>
    <small>{frame.parserId??''} {frame.packetLayout??''}</small>
    <nav>{[['fields',tr('Parsed fields','解析字段')],['raw',tr('Raw frame','原始帧')],['signal',tr('Signal quality','信号质量')]].map(([id,label])=><button key={id} aria-pressed={tab===id} onClick={()=>setTab(id)}>{label}</button>)}</nav>
    {tab==='fields'&&<table><tbody>{frame.fields?.map((f,i)=><tr key={f.fieldId??i}><th>{f.name}</th><td>{f.value}</td></tr>)}</tbody></table>}
    {tab==='raw'&&<><textarea aria-label="HEX / ASCII" readOnly rows={8} value={dump(hex)}/><div><button disabled={!hex} onClick={()=>void navigator.clipboard.writeText(hex).then(()=>setMessage(tr('Copied','已复制')),e=>setMessage(String(e)))}>{tr('Copy HEX','复制 HEX')}</button><button disabled={!hex} onClick={()=>saveBytes(hex)}>{tr('Save frame BIN','保存数据帧 BIN')}</button></div>{message&&<small role="status">{message}</small>}</>}
    {tab==='signal'&&<dl><dt>CRC</dt><dd>{frame.crcValid===true?'OK':frame.crcValid===false?'FAIL':'—'}</dd><dt>SNR (dB)</dt><dd>{frame.snrDb??'—'}</dd><dt>CFO (Hz)</dt><dd>{frame.cfoHz??'—'}</dd><dt>IQ (s)</dt><dd>{frame.recordingSeconds??'—'}</dd></dl>}
    {frame.note&&<small>{frame.note}</small>}
    {Boolean(frame.aricaMessage)&&<pre>{JSON.stringify(frame.aricaMessage,null,2)}</pre>}
  </aside>;
}
