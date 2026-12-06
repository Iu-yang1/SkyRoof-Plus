import { useState } from 'react';
import { captureGraphic, graphicDefaults, validateGraphics, type Graphic } from './sstvGraphics';

export function SstvGraphicsEditor({layers,onChange,picture}:{layers:Graphic[];onChange:(v:Graphic[])=>void;picture:File|null}) {
  const [index,setIndex]=useState(0);
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const current=layers[index];
  function commit(next:Graphic[],selected=index) {
    try {validateGraphics(next);onChange(next);setIndex(Math.max(0,Math.min(selected,next.length-1)));setError('');}
    catch(e){setError(String(e));}
  }
  function update(patch:Partial<Graphic>) {commit(layers.map((g,i)=>i===index?{...g,...patch}:g));}
  function move(delta:number) {
    const next=layers.slice(), to=index+delta;
    if(to<0||to>=next.length)return;
    [next[index],next[to]]=[next[to],next[index]];commit(next,to);
  }
  async function addImage(file:File) {
    setBusy(true);
    try {commit([...layers,await captureGraphic(file)],layers.length);}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  return <details><summary>SSTV GRAPHICS / OVERLAYS</summary>
    <fieldset disabled={busy}>
      {(['rectangle','ellipse','line'] as const).map(kind=><button key={kind} type="button" onClick={()=>commit([...layers,graphicDefaults(kind)],layers.length)}>ADD {kind.toUpperCase()}</button>)}
      <label>Import overlay image<input type="file" accept="image/*" onChange={e=>{const f=e.target.files?.[0];e.target.value='';if(f)void addImage(f);}}/></label>
      <button type="button" disabled={!picture} onClick={()=>{if(picture)void addImage(picture);}}>USE CURRENT PICTURE AS OVERLAY</button>
      <label>Graphic layer<select value={index} onChange={e=>setIndex(Number(e.target.value))}>
        {layers.map((g,i)=><option key={i} value={i}>{i+1} · {g.kind}</option>)}</select></label>
      {current&&<>
        {(['x','y','width','height','stroke','opacity'] as const).map(k=><label key={k}>Graphic {k}
          <input type="number" min={k==='width'||k==='height'?1:0} max={k==='stroke'?10:k==='opacity'?255:100} value={current[k]} onChange={e=>update({[k]:Number(e.target.value)})}/></label>)}
        <label>Graphic color<input type="color" value={current.color} onChange={e=>update({color:e.target.value})}/></label>
        {current.kind==='image'&&<>
          <label><input type="checkbox" checked={!!current.keyColor} onChange={e=>update({keyColor:e.target.checked?'#ffffff':null})}/>Transparent color key</label>
          {current.keyColor&&<label>Key color<input type="color" value={current.keyColor} onChange={e=>update({keyColor:e.target.value})}/></label>}
          <label>Key tolerance<input type="number" min={0} max={255} value={current.keyTolerance} onChange={e=>update({keyTolerance:Number(e.target.value)})}/></label>
        </>}
        <button type="button" onClick={()=>move(-1)}>MOVE BACK</button><button type="button" onClick={()=>move(1)}>MOVE FORWARD</button>
        <button type="button" onClick={()=>commit(layers.filter((_,i)=>i!==index))}>DELETE GRAPHIC</button>
      </>}
    </fieldset>
    {error&&<p role="alert">{error}</p>}
  </details>;
}
