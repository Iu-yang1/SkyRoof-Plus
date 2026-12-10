import {useEffect,useRef,useState} from 'react';
import {replayApi,type ReplayJob,type ReplaySpectrum} from './offlineReplayApi';
type Page={lines?:string[];nextCursor?:string};
type WireRow={firstSample:number;endSample:number;bins:string};
type Snapshot={attempt:string;spectrum:ReplaySpectrum};
export function useReplaySpectrumStream(job:ReplayJob|undefined,enabled:boolean){
  const [snapshot,setSnapshot]=useState<Snapshot>();
  const [previewError,setError]=useState('');
  const attempt=job?.attemptId;
  const rate=job?.sampleRate??0;
  const state=useRef(job?.state);
  state.current=job?.state;
  useEffect(()=>{
    if(!enabled||!attempt||rate<=0)return;
    const abort=new AbortController();
    let cursor='0',pending=false,drained=false;
    let rows:NonNullable<ReplaySpectrum['rows']>=[];
    setSnapshot(undefined);setError('');
    async function poll(){
      if(pending||drained||abort.signal.aborted||state.current==='Ready')return;
      pending=true;
      try{
        const page=await replayApi<Page>('/jobs/'+attempt+'/results?stream=spectrum&cursor='+cursor,{signal:abort.signal});
        if(abort.signal.aborted)return;
        cursor=page.nextCursor??cursor;
        const incoming=(page.lines??[]).map(line=>{
          const row=JSON.parse(line) as WireRow;
          return {firstSample:String(row.firstSample),endSample:String(row.endSample),
            dbfs:Array.from(atob(row.bins),ch=>ch.charCodeAt(0)-180)};
        }).filter(row=>row.dbfs.length===1024);
        if(incoming.length){
          rows=[...rows,...incoming].slice(-512);
          setSnapshot({attempt:attempt!,spectrum:{sampleRate:rate,fftSize:1024,rows}});
          setError('');
        }else if(['Completed','Cancelled','Failed','Interrupted'].includes(state.current??''))drained=true;
      }catch(e){if(!abort.signal.aborted)setError(String(e));}
      finally{pending=false;}
    }
    void poll();
    const timer=window.setInterval(()=>void poll(),33);
    return()=>{abort.abort();window.clearInterval(timer);};
  },[attempt,rate,enabled]);
  return {preview:enabled&&snapshot?.attempt===attempt?snapshot?.spectrum:undefined,previewError:enabled?previewError:''};
}
