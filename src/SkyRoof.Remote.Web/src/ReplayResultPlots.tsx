type Frame = {recordingSeconds?:number; snrDb?:number; cfoHz?:number; crcValid?:boolean|null};
export function ReplayResultPlots({frames,tr}:{frames:Frame[];tr:(en:string,zh:string)=>string}) {
  const valid=frames.filter(f=>f.crcValid===true).length;
  const failed=frames.filter(f=>f.crcValid===false).length;
  function plot(key:'snrDb'|'cfoHz',title:string,color:string) {
    const points=frames.flatMap(f=>typeof f.recordingSeconds==='number'&&Number.isFinite(f.recordingSeconds)&&typeof f[key]==='number'&&Number.isFinite(f[key])?[[f.recordingSeconds,f[key] as number]]:[]);
    if(!points.length)return <div><strong>{title}</strong><p>—</p></div>;
    const xs=points.map(p=>p[0]),ys=points.map(p=>p[1]),t0=Math.min(...xs),t1=Math.max(...xs),lo=Math.min(...ys),hi=Math.max(...ys);
    return <div style={{minWidth:0,flex:'1 1 220px'}}><strong>{title} · {lo.toFixed(1)}…{hi.toFixed(1)}</strong>
      <svg viewBox="0 0 300 90" width="100%" role="img" aria-label={title}><path d="M8 5V75H292" stroke="currentColor" opacity=".35" fill="none"/>{points.map(([x,y],i)=><circle key={i} cx={8+284*(x-t0)/Math.max(.001,t1-t0)} cy={75-65*(y-lo)/Math.max(.001,hi-lo)} r="2" fill={color}/>)}<text x="8" y="88" fontSize="9" fill="currentColor">{t0.toFixed(1)} s</text><text x="292" y="88" fontSize="9" textAnchor="end" fill="currentColor">{t1.toFixed(1)} s</text></svg></div>;
  }
  return <section aria-label={tr('Recent frame quality','近期帧质量')}><p>{tr('Displayed frames','当前显示帧')} {frames.length} · CRC OK {valid} · CRC FAIL {failed} · {tr('Unverified','未验证')} {frames.length-valid-failed}</p><div style={{display:'flex',gap:16,flexWrap:'wrap'}}>{plot('snrDb','SNR (dB)','#2db7aa')}{plot('cfoHz','CFO (Hz)','#d9a441')}</div></section>;
}
