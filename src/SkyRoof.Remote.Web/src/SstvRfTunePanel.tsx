import { useContext,useEffect,useRef,useState } from 'react';
import { DeviceHubContext, DeviceOperation, type DeviceReadback } from './host';
import { cwRecordId } from './cw-qso-workflow';
import { sstvSampleRf, type SstvObservation } from './sstvRfTune';

type Job = { JobId:string;Running:boolean;CelestialTarget?:string;ActiveRadioLink?:object|null };
export function SstvRfTunePanel({available,observation}:{available:boolean;observation?:SstvObservation|null}) {
  const hub=useContext(DeviceHubContext);
  const [delay,setDelay]=useState('');
  const [status,setStatus]=useState('');
  const [busy,setBusy]=useState(false);
  const request=useRef<AbortController|null>(null);
  const latest=useRef(observation);latest.current=observation;
  useEffect(()=>()=>request.current?.abort(),[]);
  useEffect(()=>{if(!available)request.current?.abort();},[available]);
  async function tune() {
    if(!hub||!available||request.current||!delay.trim())return;
    const ms=Number(delay);
    if(!Number.isFinite(ms)||ms<0||ms>10000){setStatus('Enter measured AF path delay (ms).');return;}
    const controller=new AbortController();request.current=controller;setBusy(true);
    try {
      const job=await hub.invoke<Job>('GetTrackingJob');
      const before=await hub.invoke<DeviceReadback>('GetCatReadback');
      if(before.ActualPtt||before.ActiveTransactionId)throw new Error('Wait for RX.');
      if(!['USB','USB-D','USBD','LSB','LSB-D','LSBD'].includes(before.RxMode.toUpperCase()))throw new Error('FM audio correction stays in AF; select USB/LSB for RF tuning.');
      const end=performance.now()+12000;
      const initial=latest.current;
      setStatus('Waiting for a new coherent SSTV sync observation…');
      let selected:SstvObservation|undefined;
      while(!controller.signal.aborted&&performance.now()<end) {
        const next=latest.current;
        if(next&&next.sampleUtcMs-ms>=before.RxReadbackUtcMilliseconds&&
           (!initial||next.session!==initial.session||next.sampleIndex!==initial.sampleIndex)){selected=next;break;}
        await new Promise(resolve=>setTimeout(resolve,100));
      }
      if(!selected||controller.signal.aborted)throw new Error('No fresh SSTV sync observation.');
      const after=await hub.invoke<DeviceReadback>('GetCatReadback');
      const coordinate=sstvSampleRf(selected,ms,before,after);
      const current=await hub.invoke<Job>('GetTrackingJob');
      if(controller.signal.aborted||latest.current?.session!==selected.session||current.JobId!==job.JobId||
         current.Running!==job.Running||JSON.stringify(current.ActiveRadioLink)!==JSON.stringify(job.ActiveRadioLink))
        throw new Error('RX source or tracking link changed.');
      if(job.Running){
        if(!job.ActiveRadioLink||job.CelestialTarget)throw new Error('SSTV RIT requires satellite radio link.');
        await hub.invoke('TuneTrackingJob',{JobId:job.JobId,RxSampleRfHz:coordinate.rf,RxSampleUtcMilliseconds:coordinate.sample,ExpectedRxLink:job.ActiveRadioLink});
        setStatus('RX RIT requested · verify next SSTV sync. No TX change.');
      }else{
        const result=await hub.invoke<DeviceReadback>('ExecuteCatCommand',{TransactionId:cwRecordId(),Operation:DeviceOperation.RxFrequency,FrequencyHz:Math.round(coordinate.rf)});
        setStatus('RX readback '+result.RxFrequencyHz+' Hz · verify next SSTV sync.');
      }
    }catch(e){setStatus(String(e));}finally{request.current=null;setBusy(false);}
  }
  return <details><summary>SSTV RF / RIT TUNE</summary>
    <small>Explicit RX-only correction. Calibrate AF delivery delay; FM uses AF correction only.</small>
    <label>Measured SSTV AF delay ms<input type="number" min={0} max={10000} value={delay} onChange={e=>setDelay(e.target.value)}/></label>
    <p>Raw sync offset: {observation?observation.rawOffsetHz.toFixed(1)+' Hz':'—'}</p>
    <button type="button" disabled={!available||!observation||!delay.trim()||busy} onClick={()=>void tune()}>APPLY SYNC TO RX / RIT</button>
    <button type="button" disabled={!busy} onClick={()=>request.current?.abort()}>CANCEL TUNE</button>
    <p role="status">{status}</p>
  </details>;
}
