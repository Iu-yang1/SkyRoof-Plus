import {replayApi,replayJson,type ReplayJob} from './offlineReplayApi';

export const activeReplay=(job:ReplayJob)=>['Ready','Running','Paused','Cancelling','Finalizing'].includes(job.state);
export const seekableReplay=(job:ReplayJob)=>['Ready','Running','Paused'].includes(job.state);

export async function restartReplay(request:object,previous:ReplayJob,targetSeconds:number,signal:AbortSignal):Promise<ReplayJob>{
  const end=Number(previous.endSample);
  if(!Number.isSafeInteger(end)||end<=0||previous.sampleRate<=0||!Number.isFinite(targetSeconds))throw new Error('Invalid playback jump target.');
  const first=Math.max(0,Math.min(end-1,Math.round(targetSeconds*previous.sampleRate)));
  const key='/jobs/'+encodeURIComponent(previous.attemptId);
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
