import {artifactUrl,replayApi,replayJson,type ReplayJob} from './offlineReplayApi';

export const activeReplay=(job:ReplayJob)=>['Ready','Running','Paused','Cancelling','Finalizing'].includes(job.state);
export const seekableReplay=(job:ReplayJob)=>['Ready','Running','Paused'].includes(job.state);

export async function restartReplay(request:object|undefined,previous:ReplayJob,targetSeconds:number,signal:AbortSignal):Promise<ReplayJob>{
  const end=Number(previous.endSample);
  if(!Number.isSafeInteger(end)||end<=0||previous.sampleRate<=0||!Number.isFinite(targetSeconds))throw new Error('Invalid playback jump target.');
  const first=Math.max(0,Math.min(end-1,Math.round(targetSeconds*previous.sampleRate)));
  const key='/jobs/'+encodeURIComponent(previous.attemptId);
  if(!request){
    const response=await fetch(artifactUrl(previous.attemptId,'request.json'),{credentials:'include',signal});
    if(!response.ok)throw new Error(await response.text());
    request=await response.json() as object;
  }
  const frozen=request as {historicalDoppler?:unknown;frequencyTrack?:unknown[]};
  if(frozen.historicalDoppler)request={...frozen,frequencyTrack:[]};
  let state=await replayApi<ReplayJob>(key,{signal});
  if(seekableReplay(state))state=await replayApi<ReplayJob>(key+'/control/stop',{method:'POST',signal});
  while(activeReplay(state)){
    signal.throwIfAborted();
    await new Promise<void>(resolve=>setTimeout(resolve,100));
    state=await replayApi<ReplayJob>(key,{signal});
  }
  if(!['Completed','Cancelled'].includes(state.state))throw new Error(state.detail??state.state);
  signal.throwIfAborted();
  return replayApi<ReplayJob>('/start',replayJson({...request,sessionId:previous.sessionId,firstSample:first,endSample:end},signal));
}
