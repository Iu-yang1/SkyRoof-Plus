import {useState} from 'react';
import {useUiLanguage} from './ui-language';

type Node=null|string|number|boolean|Node[]|{[key:string]:Node};
type Kind='object'|'array'|'string'|'number'|'boolean'|'null';
type Translate=(en:string,zh:string)=>string;
const kinds:Kind[]=['object','array','string','number','boolean','null'];
function kind(node:Node):Kind {return node===null?'null':Array.isArray(node)?'array':typeof node as Kind;}
function empty(type:Kind):Node{
  switch(type){case 'object':return {};case 'array':return [];case 'string':return '';case 'number':return 0;case 'boolean':return false;default:return null;}
}
function rename(value:Record<string,Node>,old:string,key:string):Record<string,Node>{
  if(!key.trim()||(key!==old&&Object.hasOwn(value,key)))throw new Error('Empty or duplicate property name.');
  return Object.fromEntries(Object.entries(value).map(([name,node])=>[name===old?key:name,node]));
}
function ArrayEditor({value,change,tr}:{value:Node[];change:(value:Node)=>void;tr:Translate}){
  const move=(index:number,delta:number)=>{
    const result=[...value];const next=index+delta;
    [result[index],result[next]]=[result[next],result[index]];change(result);
  };
  return <div className="schema-children">{value.map((node,index)=><details key={index} open><summary>#{index+1} · {kind(node)}</summary>
    <button disabled={index===0} onClick={()=>move(index,-1)}>{tr('Move up','上移')}</button>
    <button disabled={index===value.length-1} onClick={()=>move(index,1)}>{tr('Move down','下移')}</button>
    <button onClick={()=>change(value.filter((_,i)=>i!==index))}>{tr('Delete node','删除节点')}</button>
    <NodeEditor value={node} change={next=>change(value.map((old,i)=>i===index?next:old))} tr={tr}/>
  </details>)}<button onClick={()=>change([...value,''])}>{tr('Add child','新增子节点')}</button></div>;
}
function ObjectEditor({value,change,tr}:{value:Record<string,Node>;change:(value:Node)=>void;tr:Translate}){
  const [error,setError]=useState('');
  return <div className="schema-children">{Object.entries(value).map(([key,node])=><details key={key}><summary>{key} · {kind(node)}</summary>
    <input aria-label={tr('Property name','属性名')} defaultValue={key} onBlur={event=>{try{change(rename(value,key,event.target.value));setError('');}catch(e){setError(String(e));event.target.value=key;}}}/>
    <button onClick={()=>change(Object.fromEntries(Object.entries(value).filter(([name])=>name!==key)))}>{tr('Delete node','删除节点')}</button>
    <NodeEditor value={node} change={next=>change({...value,[key]:next})} tr={tr}/>
  </details>)}{error&&<p role="alert">{error}</p>}
  <button onClick={()=>{let key='property',index=1;while(Object.hasOwn(value,key))key='property'+index++;change({...value,[key]:''});}}>{tr('Add child','新增子节点')}</button></div>;
}
function NodeEditor({value,change,tr}:{value:Node;change:(value:Node)=>void;tr:Translate}){
  return <div className="schema-node"><label>{tr('Value type','值类型')} <select value={kind(value)} onChange={e=>change(empty(e.target.value as Kind))}>{kinds.map(type=><option key={type}>{type}</option>)}</select></label>
    {Array.isArray(value)?<ArrayEditor value={value} change={change} tr={tr}/>:value!==null&&typeof value==='object'?<ObjectEditor value={value} change={change} tr={tr}/>:
    typeof value==='string'?<textarea aria-label={tr('Property value / expression','属性值／表达式')} value={value} onChange={e=>change(e.target.value)}/>:
    typeof value==='number'?<input aria-label={tr('Property value','属性值')} type="number" step="any" value={value} onChange={e=>{if(Number.isFinite(e.target.valueAsNumber))change(e.target.valueAsNumber);}}/>:
    typeof value==='boolean'?<input aria-label={tr('Property value','属性值')} type="checkbox" checked={value} onChange={e=>change(e.target.checked)}/>:null}
  </div>;
}
function initial(source:string,norad:number):Node{
  return source?JSON.parse(source) as Node:{id:'custom',norad:[norad],endian:'be',bitOrder:'msb',default:'telemetry',layouts:{telemetry:{fields:[]}}};
}
export function ReplayDefinitionEditor({source,norad,onSave}:{source:string;norad:number;onSave:(json:string)=>void}){
  const zh=useUiLanguage()==='zh-CN';
  const tr:Translate=(en,cn)=>zh?cn:en;
  const [draft,setDraft]=useState<Node>();
  const [error,setError]=useState('');
  function open(){try{setDraft(initial(source,norad));setError('');}catch(e){setError(String(e));}}
  function save(){
    if(draft===null||typeof draft!=='object'||Array.isArray(draft)||typeof draft.id!=='string'||!draft.id.trim()||
      !Array.isArray(draft.norad)||!draft.norad.length||!draft.norad.every(id=>typeof id==='number'&&Number.isSafeInteger(id)&&id>0)||
      !draft.layouts||typeof draft.layouts!=='object'||Array.isArray(draft.layouts)){
      setError(tr('Provide a parser ID, NORAD IDs and layouts.','请填写解析器 ID、有效 NORAD 和布局。'));return;
    }
    onSave(JSON.stringify(draft));setDraft(undefined);setError('');
  }
  return <div><button type="button" onClick={open}>{tr('Edit telemetry definition','编辑遥测定义')}</button>
    {draft!==undefined&&<div className="schema-editor"><h3>{tr('Telemetry definition editor','遥测定义编辑器')}</h3>
      <NodeEditor value={draft} change={setDraft} tr={tr}/>
      <button onClick={save}>{tr('Save definition','保存定义')}</button><button onClick={()=>{setDraft(undefined);setError('');}}>{tr('Cancel','取消')}</button>
    </div>}{error&&<p role="alert">{error}</p>}</div>;
}
