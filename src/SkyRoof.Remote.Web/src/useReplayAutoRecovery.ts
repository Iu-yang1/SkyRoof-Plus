import {useEffect,useRef} from 'react';
import {replayApi,replayJson,type ReplayJob} from './offlineReplayApi';

type RecoveryOptions={ids:string[];enabled:boolean;onComplete:(job:ReplayJob)=>void;onFinished:()=>void;onError:(error:string)=>void};
export function useReplayAutoRecovery(options:RecoveryOptions){
  const latest=useRef(options);
  latest.current=options;
  const {ids,enabled}=options;
  useEffect(()=>{
    if(!enabled||ids.length<2)return;
    const abort=new AbortController();
    let pending=false,finished=false;
    async function poll(){
      if(pending||finished||abort.signal.aborted)return;
      pending=true;
      try{
        const jobs=await Promise.all(ids.map(id=>replayApi<ReplayJob>('/jobs/'+id,{signal:abort.signal})));
        if(jobs.some(j=>!['Completed','Failed','Cancelled','Interrupted'].includes(j.state)))return;
        finished=true;
        const attemptIds=jobs.filter(j=>j.state==='Completed').map(j=>j.attemptId);
        if(attemptIds.length>1){
          const result=await replayApi<ReplayJob>('/recover-arica',replayJson({attemptIds},abort.signal));
          if(!abort.signal.aborted)latest.current.onComplete(result);
        }
        if(!abort.signal.aborted)latest.current.onFinished();
      }catch(error){if(!abort.signal.aborted){latest.current.onError(String(error));if(finished)latest.current.onFinished();}}
      finally{pending=false;}
    }
    void poll();
    const timer=window.setInterval(()=>void poll(),1500);
    return()=>{abort.abort();window.clearInterval(timer);};
  },[ids,enabled]);
}
