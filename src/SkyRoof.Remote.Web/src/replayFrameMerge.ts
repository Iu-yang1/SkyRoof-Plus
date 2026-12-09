import {replayApi,type ReplayJob} from './offlineReplayApi';
type Frame={recordingId?:string;noradId?:number;framing?:string;innerTransport?:boolean;hex?:string;crcValid?:boolean;recordingSeconds?:number};
type Entry={frame:Frame;sourceAttempts:string[]};
export function mergeVerifiedReplayFrames(input:{attempt:string;frame:Frame}[]):Entry[]{
  const groups=new Map<string,Entry[]>();
  for(const {attempt,frame} of input){
    if(frame.crcValid!==true)continue;
    const key=JSON.stringify([frame.recordingId,frame.noradId,frame.framing,frame.innerTransport,frame.hex]);
    const entries=groups.get(key)??[];
    const time=frame.recordingSeconds;
    const match=typeof time==='number'&&Number.isFinite(time)&&frame.recordingId&&frame.noradId&&frame.hex
      ? entries.filter(e=>!e.sourceAttempts.includes(attempt)&&typeof e.frame.recordingSeconds==='number'&&Math.abs(e.frame.recordingSeconds-time)<=.25)
        .sort((a,b)=>Math.abs((a.frame.recordingSeconds??0)-time)-Math.abs((b.frame.recordingSeconds??0)-time))[0]:undefined;
    if(match)match.sourceAttempts.push(attempt);else entries.push({frame,sourceAttempts:[attempt]});
    groups.set(key,entries);
  }
  return [...groups.values()].flat().sort((a,b)=>(a.frame.recordingId??'').localeCompare(b.frame.recordingId??'')||(a.frame.recordingSeconds??0)-(b.frame.recordingSeconds??0));
}
export async function exportMergedReplayFrames(ids:string[],signal:AbortSignal){
  const input:{attempt:string;frame:Frame}[]=[];
  for(const id of [...new Set(ids.filter(Boolean))]){
    const job=await replayApi<ReplayJob>('/jobs/'+encodeURIComponent(id),{signal});
    if(!['Completed','Cancelled','Failed','Interrupted'].includes(job.state))throw new Error('Complete or stop grouped attempts before exporting.');
    let cursor='0';
    while(true){
      const page=await replayApi<{lines?:string[];nextCursor?:string}>('/jobs/'+encodeURIComponent(id)+'/results?stream=frames&cursor='+cursor,{signal});
      for(const line of page.lines??[])input.push({attempt:id,frame:JSON.parse(line) as Frame});
      if(!page.nextCursor||page.nextCursor===cursor)break;
      cursor=page.nextCursor;
    }
  }
  const merged=mergeVerifiedReplayFrames(input);
  const url=URL.createObjectURL(new Blob([merged.map(e=>JSON.stringify(e)).join('\n')+(merged.length?'\n':'')],{type:'application/x-ndjson'}));
  const a=document.createElement('a');a.href=url;a.download='merged-verified-frames.jsonl';a.click();
  setTimeout(()=>URL.revokeObjectURL(url),1000);
}
