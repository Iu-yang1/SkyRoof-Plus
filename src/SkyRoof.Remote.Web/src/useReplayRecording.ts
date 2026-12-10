import {useState} from 'react';
import {catalogTelemetryDescription,type CatalogSelection} from './SatelliteCatalogPicker';
import {telemetryProfiles,type TelemetryConfig} from './TelemetryProfiles';
import {newRecordingId,replayApi,replayJson,uploadReplay,type ReplayInfo,type ReplayInput,type ReplayKnot,type ReplaySpectrum} from './offlineReplayApi';
import {newSegment,type HistoricalDoppler,type Segment} from './ReplayAdvancedControls';
export const presets = { ...telemetryProfiles, 'ARICA-2': { ...telemetryProfiles['AO-73'], satellite: 'ARICA-2', noradId: 68796, modulation: 'GFSK', framing: 'AX25G3RUH', baud: 4800, deviationHz: 1200, differential: false, differentialMode: 'auto', decodeMedia: true } };
const emptyProfile: TelemetryConfig = {...telemetryProfiles['AO-73'], noradId: 0, satellite: '', transmitter: '', decodeMedia: true, input: 'iq-cf32'};
export const initialInput: ReplayInput = { recordingId: '', stationRecording: '', format: 'wave', sampleRate: 48000, bigEndian: false, swapIq: false };
export type Saved = { config?: TelemetryConfig; input?: ReplayInput; attempt?: string; fingerprint?: string };
export function load(): Saved {
  try { return JSON.parse(localStorage.getItem('skyroof.offline-telemetry.v2') ?? '{}') as Saved; }
  catch { return {}; }
}
type StationFile={name:string;finalized?:boolean};
type RecordingContext={saved:Saved;run:(action:(signal:AbortSignal)=>Promise<void>)=>Promise<void>;busy:boolean;
  setTab:(v:string)=>void;setDetail:(v:string)=>void;tr:(en:string,cn:string)=>string};
function useRecordingState(saved:Saved) {
  const [config, setConfig] = useState<TelemetryConfig>(saved.config ?? emptyProfile);
  const [input, setInput] = useState<ReplayInput>(saved.input ?? initialInput);
  const [fingerprint, setFingerprint] = useState(saved.fingerprint ?? '');
  const [file, setFile] = useState<File>();
  const [stationFiles, setStationFiles] = useState<StationFile[]>([]);
  const [info, setInfo] = useState<ReplayInfo>();
  const [segments, setSegments] = useState<Segment[]>([]);
  const [pendingGroup,setPendingGroup]=useState<{recordings:File[];list:File[];append:boolean}>();
  const [first, setFirst] = useState(0);
  const [end, setEnd] = useState(0);
  const [offset, setOffset] = useState(0);
  const [afcSearch, setAfcSearch] = useState(0);
  const [afcConfidence, setAfcConfidence] = useState(8);
  const [bandwidth, setBandwidth] = useState(0);
  const [conjugate, setConjugate] = useState(false);
  const [speed, setSpeed] = useState(1);
  const [utc, setUtc] = useState('');
  const [historical, setHistorical] = useState<HistoricalDoppler>();
  const [autoTune, setAutoTune] = useState(true);
  const [track, setTrack] = useState<ReplayKnot[]>([]);
  const [spectrum, setSpectrum] = useState<ReplaySpectrum>();
  return {config,setConfig,input,setInput,fingerprint,setFingerprint,file,setFile,stationFiles,setStationFiles,info,setInfo,segments,setSegments,pendingGroup,setPendingGroup,first,setFirst,end,setEnd,offset,setOffset,afcSearch,setAfcSearch,afcConfidence,setAfcConfidence,bandwidth,setBandwidth,conjugate,setConjugate,speed,setSpeed,utc,setUtc,historical,setHistorical,autoTune,setAutoTune,track,setTrack,spectrum,setSpectrum};
}

function recordingActions(state:ReturnType<typeof useRecordingState>,setDetail:RecordingContext['setDetail']) {
  const {setInput,setInfo,setSpectrum,setConfig,setUtc,setTrack,setHistorical,setAutoTune,setOffset,setBandwidth,setAfcSearch,setConjugate,setFirst,setEnd}=state;
  function changeInput(next: ReplayInput) {
    setInput(next); setInfo(undefined); setSpectrum(undefined);
  }
  function resetRecording() {
    setConfig({...emptyProfile}); setUtc(''); setTrack([]); setHistorical(undefined); setAutoTune(true);
    setOffset(0); setBandwidth(0); setAfcSearch(0); setConjugate(false);
    setFirst(0); setEnd(0); setDetail('');
  }
  function loadProfile(selection: CatalogSelection) {
    const profile = selection.transmitter.telemetry;
    if (!profile) return;
    setDetail(profile.source);
    setConfig(catalogConfig(selection));
  }

  return {changeInput,resetRecording,loadProfile};
}

export function useReplayRecording({saved,run,busy,setTab,setDetail,tr}:RecordingContext) {
  const state=useRecordingState(saved);
  const {config,setConfig,input,setInput,fingerprint,setFingerprint,file,setFile,info,setInfo,setSegments,pendingGroup,setPendingGroup,setFirst,setEnd,setUtc,setSpectrum}=state;
  const {changeInput,resetRecording,loadProfile}=recordingActions(state,setDetail);
  async function pickFiles(files: FileList | null, append = false) {
    if (!files || busy) return;
    const list = Array.from(files);
    const recordings = list.filter(f => !/\.(json|sigmf-meta)$/i.test(f.name));
    if (!append) setSegments([]);
    if (recordings.length > 1 || append) {
      if(recordings.some(f=>!/\.(wav|rf64|sigmf-data)$/i.test(f.name))){
        setPendingGroup({recordings,list,append});setTab('advanced');setDetail(tr('Confirm raw sample rate and IQ order, then import.','请确认 Raw IQ 采样率与 IQ 顺序，然后导入。'));return;
      }
      setPendingGroup(undefined);
      await run(signal => importSegments(recordings, list, signal, append));
      return;
    }
    setPendingGroup(undefined);
    const next = recordings[0];
    if (!next) return;
    const sidecar = list.find(f => f.name === next.name + '.json' || (/\.sigmf-data$/i.test(next.name) && f.name === next.name.replace(/\.sigmf-data$/i,'.sigmf-meta')));
    const metadataJson = sidecar ? await sidecar.text() : '';
    setFile(next); resetRecording();
    const fp = [next.name, next.size, next.lastModified].join(':');
    const id = fp === fingerprint && input.recordingId ? input.recordingId : newRecordingId();
    setFingerprint(fp);
    const format = /\.if\.wav$/i.test(next.name) ? 'real-if' : /\.sigmf-data$/i.test(next.name) ? 'sigmf' :
      /\.(wav|rf64)$/i.test(next.name) ? 'wave' : /\.cs16$/i.test(next.name) ? 'cs16' : /\.cu8$/i.test(next.name) ? 'cu8' : 'cf32';
    const chosen = { ...initialInput, recordingId: id, format, metadataJson };
    changeInput(chosen);
    if (format === 'wave' || format === 'real-if' || (format === 'sigmf' && metadataJson)) void run(signal => inspectSource(chosen, next, signal, true));
    else { setTab('advanced'); setDetail(tr('Confirm format and sample rate, then import.','确认录制格式和采样率后导入。')); }
  }
  async function inspectSource(source: ReplayInput, selectedFile: File | undefined, signal: AbortSignal, infer: boolean, displayName?:string) {
    if (selectedFile && !source.stationRecording) await uploadReplay(selectedFile, source.recordingId, bytes => setDetail(bytes + ' / ' + selectedFile.size + ' bytes'), signal);
    const next = await replayApi<ReplayInfo>('/inspect', replayJson(source, signal));
    const resolved = next.input ?? source;
    setInfo(next); setInput(resolved); setFirst(0); setEnd(Number(next.sampleCount) / next.sampleRate);
    const metadata = next.metadataJson ? JSON.parse(next.metadataJson) as { startUtc?: string; warning?: string;
      events?: {noradId?: number; transmitterId?: string; transmitter?: string}[] } : {};
    setUtc(metadata.startUtc ?? '');
    setDetail(metadata.warning ?? '');
    if (infer) {
      const result=await inferRecordingProfile(metadata,displayName??selectedFile?.name??source.stationRecording,signal);
      if(result.config)setConfig(result.config);
      if(result.message)setDetail(tr(result.message[0],result.message[1]));
    }
    setTab('signal');
    const previewEnd = Math.min(Number(next.sampleCount), 2000000);
    if (previewEnd > 0) {
      const preview = await replayApi<ReplaySpectrum>('/spectrum', replayJson({ input: resolved, firstSample: 0, endSample: previewEnd, fftSize: 1024, rows: 128 }, signal));
      setSpectrum(preview);
    }
  }
  async function inspect(signal: AbortSignal) {
    if(pendingGroup){await importSegments(pendingGroup.recordings,pendingGroup.list,signal,pendingGroup.append);setPendingGroup(undefined);return;}
    await inspectSource(input, file, signal, config.noradId <= 0);
  }
  async function importSegments(recordings:File[], list:File[], signal:AbortSignal, append:boolean) {
    const imported:Segment[]=[];
    for(const f of recordings) {
      const sidecar=list.find(m=>m.name===f.name+'.json'||(/\.sigmf-data$/i.test(f.name)&&m.name===f.name.replace(/\.sigmf-data$/i,'.sigmf-meta')));
      const metadataJson=sidecar?await sidecar.text():'';
      const format=/\.if\.wav$/i.test(f.name)?'real-if':/\.sigmf-data$/i.test(f.name)?'sigmf':/\.(wav|rf64)$/i.test(f.name)?'wave':/\.cs16$/i.test(f.name)?'cs16':/\.cu8$/i.test(f.name)?'cu8':'cf32';
      const source={...initialInput,recordingId:newRecordingId(),format,metadataJson,sampleRate:input.sampleRate,bigEndian:input.bigEndian,swapIq:input.swapIq};
      await uploadReplay(f,source.recordingId,bytes=>setDetail(f.name+' · '+bytes+' / '+f.size+' bytes'),signal);
      const next=await replayApi<ReplayInfo>('/inspect',replayJson(source,signal));
      imported.push(newSegment(f.name,next,source));
    }
    setSegments(old=>append?[...old,...imported]:imported);
    if(imported.length&&(!append||!info)){
      setFile(undefined);resetRecording();
      await inspectSource(imported[0].input,undefined,signal,true,imported[0].name);
    }
    setDetail(imported.length+' '+tr('recordings ready','份录制就绪'));
  }
  return {...state,changeInput,resetRecording,pickFiles,inspectSource,inspect,loadProfile};
}

type RecordingMetadata={events?:{noradId?:number;transmitterId?:string;transmitter?:string}[]};
type Inference={config?:TelemetryConfig;message?:[string,string]};
function catalogConfig(selection:CatalogSelection):TelemetryConfig {
  const profile=selection.transmitter.telemetry;
  if(!profile)return {...emptyProfile};
  const {source:_,...settings}=profile;
  return {...emptyProfile,...settings,noradId:selection.satellite.norad,satellite:selection.satellite.name,
    transmitter:catalogTelemetryDescription(selection.transmitter),downlinkHz:selection.transmitter.link.downlinkLowHz,
    differential:profile.differentialMode==='differential'};
}
async function inferRecordingProfile(metadata:RecordingMetadata,filename:string,signal:AbortSignal):Promise<Inference>{
  const ids=[...new Set((metadata.events??[]).map(e=>e.noradId).filter(id=>id&&id>0))];
  if(ids.length>1)return {message:['Multiple satellites recorded; select a decoder.','录制包含多个卫星，请选择解码器。']};
  if(ids.length===1){
    const txIds=[...new Set((metadata.events??[]).map(e=>e.transmitterId).filter(Boolean))];
    const txNames=[...new Set((metadata.events??[]).map(e=>e.transmitter).filter(Boolean))];
    const ambiguous:Inference={message:['Select the recorded transmitter.','请选择录制对应的转发器。']};
    if(txIds.length>1||(!txIds.length&&txNames.length>1))return ambiguous;
    try{
      const response=await fetch('/api/v1/catalog/satellites?q='+encodeURIComponent('@telemetry:'+ids[0]),{credentials:'include',signal});
      if(response.ok){
        const satellites=await response.json() as CatalogSelection['satellite'][];
        const candidates=satellites.filter(s=>s.norad===ids[0]).flatMap(satellite=>satellite.transmitters.filter(t=>t.telemetry).map(transmitter=>({satellite,transmitter})));
        const exact=candidates.filter(c=>txIds.length===1?c.transmitter.id===txIds[0]:txNames.length===1&&c.transmitter.description===txNames[0]);
        const match=exact.length===1?exact[0]:!txIds.length&&!txNames.length&&candidates.length===1?candidates[0]:undefined;
        if(match)return {config:catalogConfig(match)};
        if(candidates.length)return ambiguous;
      }
    }catch(error){if(signal.aborted)throw error;}
  }
  const preset=Object.values(presets).find(p=>ids.length===1?p.noradId===ids[0]:filename.toLowerCase().includes(p.satellite.toLowerCase()));
  return preset?{config:{...preset,decodeMedia:true,input:'iq-cf32'},message:['Preset suggested; verify the transmitter and frequency.','已推荐预设，请确认转发器及频率。']}: {};
}
