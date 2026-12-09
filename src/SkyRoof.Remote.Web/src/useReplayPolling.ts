import {useCallback,useEffect,useState} from 'react';
import {replayApi,type ReplayJob,type ReplayResult} from './offlineReplayApi';

export type FramePage = {cursor:string; count:number};
type Page = { lines?: string[]; nextCursor?: string };
type StateSetter<T> = (value:T | ((old:T)=>T))=>void;
type PollOptions = { attempt:string; active:boolean; transportIds:string;
  setJob:StateSetter<ReplayJob|undefined>;setFrames:StateSetter<ReplayResult[]>;setProducts:StateSetter<ReplayResult[]>;
  setSelected:StateSetter<ReplayResult|undefined>;setTransportJobs:StateSetter<ReplayJob[]>;setError:StateSetter<string> };
export function useReplayPolling({attempt,active,transportIds,setJob,setFrames,setProducts,setSelected,setTransportJobs,setError}:PollOptions){
  const [framePages,setFramePages]=useState<FramePage[]>([]);
  const [frameCounts,setFrameCounts]=useState({verified:0,failed:0,unverified:0});
  const readFramePage=useCallback(async(entry:FramePage,signal:AbortSignal)=>{
    const response=await replayApi<Page>('/jobs/'+attempt+'/results?stream=frames&cursor='+entry.cursor,{signal});
    return (response.lines??[]).slice(0,entry.count).map(line=>JSON.parse(line) as ReplayResult);
  },[attempt]);
  useEffect(() => {
    if (!attempt || !active) return;
    const abort = new AbortController();
    let pending = false, frameCursor = '0', productCursor = '0';
    setFrames([]); setProducts([]); setSelected(undefined); setJob(undefined);
    setFramePages([]);setFrameCounts({verified:0,failed:0,unverified:0});
    async function page(stream: string, cursor: string) {
      return replayApi<Page>('/jobs/' + attempt + '/results?stream=' + stream + '&cursor=' + cursor, { signal: abort.signal });
    }
    async function poll() {
      if (pending || abort.signal.aborted) return;
      pending = true;
      try {
        const [next, f, p] = await Promise.all([
          replayApi<ReplayJob>('/jobs/' + attempt, { signal: abort.signal }),
          page('frames', frameCursor), page('products', productCursor)]);
        if (abort.signal.aborted) return;
        setJob(next);
        const start=frameCursor;
        frameCursor = f.nextCursor ?? frameCursor; productCursor = p.nextCursor ?? productCursor;
        const decodedFrames = (f.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedFrames.length) {
          setFramePages(old=>[...old,{cursor:start,count:decodedFrames.length}]);
          const verified=decodedFrames.filter(frame=>frame.crcValid===true).length;
          const failed=decodedFrames.filter(frame=>frame.crcValid===false).length;
          setFrameCounts(old=>({verified:old.verified+verified,failed:old.failed+failed,unverified:old.unverified+decodedFrames.length-verified-failed}));
          setFrames(decodedFrames);
        }
        const decodedProducts = (p.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedProducts.length) setProducts(old => [...old, ...decodedProducts]);
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 900);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [attempt, active,setJob,setFrames,setProducts,setSelected,setError]);

  useEffect(()=>{
    if(!transportIds||!active)return;
    const abort=new AbortController();
    let pending=false;
    async function pollGroup(){
      if(pending||abort.signal.aborted)return;
      pending=true;
      try{
        const jobs=await Promise.all(transportIds.split(',').map(id=>replayApi<ReplayJob>('/jobs/'+id,{signal:abort.signal})));
        if(!abort.signal.aborted)setTransportJobs(jobs);
      }catch(e){if(!abort.signal.aborted)setError(String(e));}
      finally{pending=false;}
    }
    void pollGroup();
    const timer=window.setInterval(()=>void pollGroup(),900);
    return()=>{abort.abort();window.clearInterval(timer);};
  },[transportIds,active,setTransportJobs,setError]);
  return {framePages,frameCounts,readFramePage};
}
