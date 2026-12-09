import { useEffect, useRef, useState } from 'react';
import { ReplayDerivedPanel } from './ReplayDerivedPanel';
import { useReplayWorkbench } from './useReplayWorkbench';
import { ReplaySource, ReplayTransport, ReplaySignal, ReplayResults, ReplaySettings, ReplayTools } from './ReplayWorkbenchViews';

export function OfflineTelemetryPanel() {
  const workbench=useReplayWorkbench();
  const analysis=useRef<HTMLDialogElement>(null);
  const [analysisOpen,setAnalysisOpen]=useState(false);
  useEffect(()=>{if(analysisOpen)analysis.current?.showModal();},[analysisOpen]);
  const {tr,tab,setTab,error,detail,busy,job,progress,hasSource,info,frames}=workbench;
  return <section className="replay-workbench" aria-label={tr('Offline telemetry decoder','离线遥测解码')}>
    <ReplaySource {...workbench}/>
    <div className="replay-signal-region"><ReplaySignal {...workbench}/></div>
    <ReplayTransport {...workbench}/>
    <nav className="replay-tabs" aria-label={tr('Replay views','回放视图')}>
      {[['signal',tr('Signal & decode','信号与解码')],['results',tr('Results','遥测结果')],['advanced',tr('Advanced','高级设置')],['tools',tr('Analysis tools','分析工具')]].map(([id,label])=><button key={id} aria-pressed={tab===id} onClick={()=>setTab(id)}>{label}</button>)}
    </nav>
    <div className="replay-content">
      {(tab === 'signal' || tab === 'results') && <ReplayResults {...workbench}/>}
      {tab === 'advanced' && <ReplaySettings {...workbench}/>}
      {tab === 'tools' && <><button onClick={()=>setAnalysisOpen(true)}>{tr('Open analysis workspace','打开分析工作区')}</button>{!analysisOpen&&<><ReplayTools {...workbench}/><ReplayDerivedPanel {...workbench}/></>}</>}
    </div>
    {analysisOpen&&<dialog ref={analysis} onClose={()=>setAnalysisOpen(false)} style={{width:'min(1100px,94vw)',maxHeight:'88vh',overflow:'auto',background:'#101b2a',color:'#d6e7f4'}}><button onClick={()=>analysis.current?.close()}>{tr('Close','关闭')}</button><ReplayTools {...workbench}/><ReplayDerivedPanel {...workbench}/></dialog>}
    <footer className="replay-status" role={error?'alert':'status'}>
      <span>{error || (busy ? detail : "") || (job ? job.state+' · '+(100*progress).toFixed(1)+'%'+(job.appliedOffsetHz!==undefined?' · '+job.appliedOffsetHz.toFixed(1)+' Hz ('+(job.tuningBasis??'')+')':'')+' · '+(job.detail??'') : detail || (hasSource ? info ? tr('Recording ready','录制就绪') : tr('Inspect recording','检查录制') : tr('Open a recording to begin','打开录制开始')))}</span>
      <button onClick={()=>setTab('results')}>{tr('Latest frames','最近帧')} {frames.filter(f=>f.crcValid===true).length} OK / {frames.filter(f=>f.crcValid===false).length} FAIL / {frames.filter(f=>f.crcValid==null).length} {tr("unverified","未验证")}</button>
    </footer>
  </section>;
}
