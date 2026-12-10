import {useEffect,useRef,useState} from 'react';
import type {ReplayResult} from './offlineReplayApi';

type Translate=(en:string,zh:string)=>string;
export function framePayloadStatus(frame:ReplayResult,tr:Translate){
  if(frame.crcValid===false)return tr('CRC failed','CRC 失败');
  switch(frame.payloadStatus){
    case 'partial':return tr('Partial payload','部分业务字段');
    case 'route-mismatch':return tr('Protocol route mismatch','协议路由不匹配');
    case 'ambiguous-definition':return tr('Ambiguous definitions','协议定义存在歧义');
    case 'parser-error':return tr('Parser error','解析异常');
    case 'header-only':return tr('Header only','仅识别协议头');
    case 'unknown-packet':return tr('Unknown packet type','未知数据包类型');
    case 'unparsed':return tr('Unparsed — raw frame retained','业务未解析 — 已保留原始帧');
    default:return frame.fields?.length?tr('Fields available','存在已解析字段'):tr('Unparsed — raw frame retained','业务未解析 — 已保留原始帧');
  }
}
function spans(field:NonNullable<ReplayResult['fields']>[number]) {
  return field.bitSpans?.length ? field.bitSpans : field.bitOffset!=null&&field.bitLength!=null&&field.bitLength>0 ? [{bitOffset:field.bitOffset,bitLength:field.bitLength}] : [];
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
  const raw=useRef<HTMLTextAreaElement>(null);
  const [fieldIndex,setFieldIndex]=useState(-1);
  const [range,setRange]=useState<[number,number]>();
  const positions=[...dump(hex).matchAll(/^(\w+)  ((?:[0-9A-F]{2} ?)+)/gm)].flatMap(m=>[...m[2].matchAll(/[0-9A-F]{2}/g)].map(b=>(m.index??0)+m[1].length+2+(b.index??0)));
  useEffect(()=>{
    if(tab==='raw'&&range&&raw.current){
      const [start,end]=range;
      raw.current.focus();raw.current.setSelectionRange(start,end);
    }
  },[tab,range]);
  function locateField(index:number,span:{bitOffset:number;bitLength:number}){
    const first=positions[Math.floor(span.bitOffset/8)],last=positions[Math.floor((span.bitOffset+span.bitLength-1)/8)];
    if(first===undefined||last===undefined)return;
    setFieldIndex(index);setRange([first,last+2]);setTab('raw');
  }
  function locateBytes(){
    const pos=raw.current?.selectionStart??-1;
    const byte=positions.findIndex(p=>pos>=p&&pos<p+2);
    if(byte<0)return;
    const index=frame.fields?.findIndex(f=>spans(f).some(s=>s.bitOffset<(byte+1)*8&&s.bitOffset+s.bitLength>byte*8))??-1;
    if(index>=0){setFieldIndex(index);setTab('fields');}
  }
  return <aside className="replay-inspector" aria-label={tr('Frame details','遥测帧详情')}>
    <header><strong>{tr('Frame details','遥测帧详情')}</strong><label><input type="checkbox" checked={pinned} onChange={e=>setPinned(e.target.checked)}/>{tr('Pin frame','固定当前帧')}</label><button onClick={close}>{tr('Close','关闭')}</button></header>
    <small>{frame.capturedUtc??tr('UTC unknown','UTC 未知')} · {framePayloadStatus(frame,tr)}</small>
    <small>{frame.parserId??''} {frame.packetLayout??''}</small>
    <nav>{[['fields',tr('Parsed fields','解析字段')],['raw',tr('Raw frame','原始帧')],['signal',tr('Signal quality','信号质量')]].map(([id,label])=><button key={id} aria-pressed={tab===id} onClick={()=>setTab(id)}>{label}</button>)}</nav>
    {tab==='fields'&&<table><tbody>{frame.fields?.map((f,i)=><tr key={f.fieldId??i} aria-selected={i===fieldIndex} style={i===fieldIndex?{background:'#284b63'}:undefined}><th>{f.name}</th><td>{f.value}{f.rawValue!=null&&<small> · {String(f.rawValue)}</small>}{spans(f).map((span,k)=><button key={k} onClick={()=>locateField(i,span)}>{tr('Locate bytes','定位字节')} {span.bitOffset}:{span.bitLength}</button>)}</td></tr>)}</tbody></table>}
    {tab==='raw'&&<><textarea ref={raw} aria-label="HEX / ASCII" readOnly rows={8} value={dump(hex)}/><div><button onClick={locateBytes}>{tr("Locate field","定位字段")}</button><button disabled={!hex} onClick={()=>void navigator.clipboard.writeText(hex).then(()=>setMessage(tr('Copied','已复制')),e=>setMessage(String(e)))}>{tr('Copy HEX','复制 HEX')}</button><button disabled={!hex} onClick={()=>saveBytes(hex)}>{tr('Save frame BIN','保存数据帧 BIN')}</button></div>{message&&<small role="status">{message}</small>}</>}
    {tab==='signal'&&<dl><dt>CRC</dt><dd>{frame.crcValid===true?'OK':frame.crcValid===false?'FAIL':'—'}</dd><dt>SNR (dB)</dt><dd>{frame.snrDb??'—'}</dd><dt>CFO (Hz)</dt><dd>{frame.cfoHz??'—'}</dd><dt>IQ (s)</dt><dd>{frame.recordingSeconds??'—'}</dd></dl>}
    {frame.note&&<small>{frame.note}</small>}
    {Boolean(frame.aricaMessage)&&<pre>{JSON.stringify(frame.aricaMessage,null,2)}</pre>}
  </aside>;
}
