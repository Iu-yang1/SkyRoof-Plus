import { useContext, useEffect, useRef, useState } from 'react';
import { WorkspaceActiveContext } from './host';
import { useUiLanguage } from './ui-language';
import { newRecordingId, replayApi, replayJson,
  type ReplayJob, type ReplayResult } from './offlineReplayApi';
import { useReplayRecording,load } from './useReplayRecording';
import { useReplayAutoRecovery } from './useReplayAutoRecovery';
import { newSegment } from './ReplayAdvancedControls';

const key = 'skyroof.offline-telemetry.v2';
type Page = { lines?: string[]; nextCursor?: string };
type ReplayComparison = { job: ReplayJob; offsetHz?: number; bandwidthHz?: number; verifiedCount?: string;
  failedCrcCount?: string; unverifiedCount?: string; productCount?: string; meanVerifiedSnrDb?: number; };

export function useReplayWorkbench() {
  const active = useContext(WorkspaceActiveContext);
  const zh = useUiLanguage() === 'zh-CN';
  const tr = (en: string, cn: string) => zh ? cn : en;
  const [saved] = useState(load);
  const [tab, setTab] = useState('signal');
  const [job, setJob] = useState<ReplayJob>();
  const [attempt, setAttempt] = useState(saved.attempt ?? '');
  const [history, setHistory] = useState<ReplayJob[]>([]);
  const [batchOffsets, setBatchOffsets] = useState('');
  const [batchIds, setBatchIds] = useState<string[]>([]);
  const [transportJobs,setTransportJobs]=useState<ReplayJob[]>([]);
  const transportIds=transportJobs.map(j=>j.attemptId).join(',');
  const [aricaIds, setAricaIds] = useState<string[]>([]);
  const [autoRecover,setAutoRecover]=useState(true);
  const [autoRecoveryJobs,setAutoRecoveryJobs]=useState<string[]>([]);
  const [comparison, setComparison] = useState<ReplayComparison[]>([]);
  const [frames, setFrames] = useState<ReplayResult[]>([]);
  const [products, setProducts] = useState<ReplayResult[]>([]);
  const [selected, setSelected] = useState<ReplayResult>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [detail, setDetail] = useState('');
  const operation = useRef<AbortController | null>(null);

  const recording=useReplayRecording({saved,run,busy,setTab,setDetail,tr});
  const {config,input,fingerprint,file,info,segments,setSegments,first,end,offset,afcSearch,afcConfidence,bandwidth,conjugate,speed,utc,historical,autoTune,track}=recording;

  useEffect(() => {
    localStorage.setItem(key, JSON.stringify({ config, input, attempt, fingerprint }));
  }, [config, input, attempt, fingerprint]);
  useEffect(() => () => operation.current?.abort(), []);
  useEffect(() => {
    if (!attempt || !active) return;
    const abort = new AbortController();
    let pending = false, frameCursor = '0', productCursor = '0';
    setFrames([]); setProducts([]); setSelected(undefined); setJob(undefined);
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
        frameCursor = f.nextCursor ?? '0'; productCursor = p.nextCursor ?? '0';
        const decodedFrames = (f.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedFrames.length) setFrames(old => [...old, ...decodedFrames].slice(-500));
        const decodedProducts = (p.lines ?? []).map(s => JSON.parse(s) as ReplayResult);
        if (decodedProducts.length) setProducts(old => [...old, ...decodedProducts].slice(-200));
      } catch (e) { if (!abort.signal.aborted) setError(String(e)); }
      finally { pending = false; }
    }
    void poll();
    const timer = window.setInterval(() => void poll(), 900);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [attempt, active]);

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
  },[transportIds,active]);

  useReplayAutoRecovery({ids:autoRecoveryJobs,enabled:autoRecover&&Boolean(active),onComplete:job=>{setHistory(old=>[job,...old]);setAttempt(job.attemptId);setJob(job);setTransportJobs([job]);setTab('results');},onFinished:()=>setAutoRecoveryJobs([]),onError:setError});

  async function run(action: (signal: AbortSignal) => Promise<void>) {
    if (operation.current) return;
    const controller = new AbortController();
    operation.current = controller; setBusy(true); setError('');
    try { await action(controller.signal); }
    catch (e) { if (!controller.signal.aborted) setError(String(e)); }
    finally { operation.current = null; setBusy(false); }
  }
  function range() {
    if (!info) throw new Error('Inspect recording first.');
    return { firstSample: Math.round(first * info.sampleRate),
      endSample: Math.min(Number(info.sampleCount), Math.round(end * info.sampleRate)) };
  }
  function parseTrack() {
    const points = [...track].sort((a,b)=>a.sampleIndex-b.sampleIndex);
    if (points.some(p=>!Number.isSafeInteger(p.sampleIndex)||p.sampleIndex<0||!Number.isFinite(p.offsetHz)) || new Set(points.map(p=>p.sampleIndex)).size!==points.length)
      throw new Error('Enter unique, valid trajectory times and frequencies.');
    return points;
  }
  function buildRequest(segmented = false) {
    return {
      input, profile: { ...config, enabled: true, input: 'iq-cf32', kissPort: 0, uploadSatnogs: false },
      ...(segmented ? {} : range()), offsetHz: offset, ...(bandwidth > 0 ? { bandwidthHz: bandwidth } : {}),
      conjugate, speed, recordingStartUtc: utc, frequencyTrack: parseTrack(), afcSearchHz: afcSearch, afcMinPeakDb: afcConfidence,
      autoTune: autoTune && !historical && !track.length, ...(historical ? { historicalDoppler: {...historical,centerTrack:[...historical.centerTrack].sort((a,b)=>a.sampleIndex-b.sampleIndex)} } : {})
    };
  }
  async function start(signal: AbortSignal) {
    if (segments.length) { await startSegments(signal); return; }
    const next = await replayApi<ReplayJob>('/start', replayJson(buildRequest(), signal));
    setHistory(old=>[next,...old.filter(j=>j.attemptId!==next.attemptId)]);
    setAttempt(next.attemptId); setJob(next);setTransportJobs([next]);
  }
  async function startBatch(signal: AbortSignal) {
    const offsets = batchOffsets.split(',').map(s => s.trim()).filter(Boolean).map(Number);
    if (!offsets.length || offsets.some(v => !Number.isFinite(v))) throw new Error('Enter comma-separated offsets in Hz.');
    const base = buildRequest();
    const reply = await replayApi<{entries?: {index?: number; job?: ReplayJob; error?: string}[]}>('/batch',
      replayJson({sessionId: newRecordingId(), attempts: offsets.map(offsetHz => ({...base, offsetHz, autoTune:false}))}, signal));
    const entries = reply.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId));setTransportJobs(jobs);
    setHistory(old => [...jobs, ...old]);
    if (jobs.length) setAttempt(jobs[0].attemptId);
    setDetail(entries.filter(e => e.error).map(e => (e.index ?? 0) + ': ' + e.error).join('\n'));
  }
  async function compare(signal: AbortSignal) {
    const ids = batchIds.length ? [...batchIds] : history.filter(j => j.sessionId === job?.sessionId).map(j => j.attemptId);
    if (attempt && !ids.includes(attempt)) ids.push(attempt);
    const reply = await replayApi<{ comparisons?: ReplayComparison[] }>('/compare', replayJson({ attemptIds: ids }, signal));
    setComparison(reply.comparisons ?? []);
  }
  async function startSegments(signal: AbortSignal) {
    if(!segments.length)throw new Error('Add recording files.');
    for(const segment of segments){
      const metadata=segment.info.metadataJson?JSON.parse(segment.info.metadataJson) as {events?:{noradId?:number}[]}: {};
      if(metadata.events?.some(e=>e.noradId&&e.noradId!==config.noradId))throw new Error('Selected recordings contain different satellites. Decode them separately.');
    }
    const manifest=segments.map(({input,continuousWithPrevious,startUtc,centerHz,offsetHz},i)=>({input,continuousWithPrevious:i>0&&continuousWithPrevious,startUtc,centerHz,offsetHz}));
    const result = await replayApi<{entries?: {job?: ReplayJob; error?: string}[]}>('/segments',
      replayJson({...buildRequest(true), input: {format: 'segments', segments:manifest}}, signal));
    const entries = result.entries ?? [];
    const jobs = entries.flatMap(entry => entry.job ? [entry.job] : []);
    setBatchIds(jobs.map(j => j.attemptId));setTransportJobs(jobs); setHistory(old => [...jobs, ...old]);
    setAutoRecoveryJobs(autoRecover&&config.noradId===68796&&jobs.length>1?jobs.map(j=>j.attemptId):[]);
    if (jobs.length) {setAttempt(jobs[0].attemptId);setJob(jobs[0]);}
    setDetail(entries.filter(e => e.error).map(e => e.error).join('\n'));
  }
  function addSegment() {
    if(info)setSegments(old=>[...old,newSegment(file?.name||input.stationRecording||'Recording',info,input,utc)]);
  }
  async function recoverArica(signal: AbortSignal) {
    const next = await replayApi<ReplayJob>('/recover-arica', replayJson({attemptIds:aricaIds}, signal));
    setHistory(old => [next, ...old]); setAttempt(next.attemptId); setJob(next);setTransportJobs([next]);setTab('results');
  }
  async function control(operationName: string) {
    try {
      const targets=(transportJobs.length?transportJobs:job?[job]:[]).filter(j=>operationName==='pause'?j.state==='Running':
        operationName==='resume'?j.state==='Paused':['Ready','Running','Paused'].includes(j.state));
      const updated=await Promise.all(targets.map(j=>replayApi<ReplayJob>('/jobs/'+j.attemptId+'/control/'+operationName,{method:'POST'})));
      setTransportJobs(old=>old.map(j=>updated.find(v=>v.attemptId===j.attemptId)??j));
      const selected=updated.find(j=>j.attemptId===attempt);if(selected)setJob(selected);
    } catch (e) { setError(String(e)); }
  }
  const current = Number(job?.samplesConsumed ?? 0);
  const transport=transportJobs.length?transportJobs:job?[job]:[];
  const groupDuration=transport.reduce((sum,j)=>sum+Math.max(0,Number(j.endSample??0)-Number(j.firstSample??0))/Math.max(1,j.sampleRate),0);
  const groupConsumed=transport.reduce((sum,j)=>sum+Math.max(0,Math.min(Number(j.samplesConsumed??0),Number(j.endSample??0))-Number(j.firstSample??0))/Math.max(1,j.sampleRate),0);
  const progress=groupDuration>0?Math.min(1,groupConsumed/groupDuration):0;
  const canPause=transport.some(j=>j.state==='Running'),canResume=transport.some(j=>j.state==='Paused'),
    canStop=transport.some(j=>['Ready','Running','Paused'].includes(j.state));
  const hasSource = Boolean(input.recordingId || input.stationRecording);
  const duration = info ? Number(info.sampleCount) / info.sampleRate : 0;
  const selectedJobCurrent = job && job.recordingId === info?.input?.recordingId;
  return {...recording,active,tr,tab,setTab,job,attempt,setAttempt,history,setHistory,batchOffsets,setBatchOffsets,batchIds,aricaIds,setAricaIds,autoRecover,setAutoRecover,comparison,frames,products,selected,setSelected,busy,error,setError,detail,operation,current,progress,canPause,canResume,canStop,groupDuration,groupConsumed,transportJobs,hasSource,duration,selectedJobCurrent,run,range,parseTrack,start,startBatch,compare,startSegments,addSegment,recoverArica,control};
}

