import type { CwCatCoordinate } from './cw-qso-workflow';
export type SstvObservation = { session:string; sampleIndex:string; sampleUtcMs:number; rawOffsetHz:number };
export function sstvSampleRf(observation:SstvObservation, delayMs:number, before:CwCatCoordinate, after:CwCatCoordinate) {
  const sample=observation.sampleUtcMs-delayMs;
  const sign=['USB','USB-D','USBD'].includes(before.RxMode.toUpperCase())?1:
    ['LSB','LSB-D','LSBD'].includes(before.RxMode.toUpperCase())?-1:0;
  const offset=observation.rawOffsetHz;
  if(!sign)throw new Error('SSTV RF tune requires USB/LSB. FM audio pitch is not RF offset.');
  if(!Number.isFinite(delayMs)||delayMs<0||delayMs>10000||!Number.isFinite(sample)||!Number.isFinite(offset)||
     !Number.isFinite(before.RxReadbackUtcMilliseconds)||!Number.isFinite(after.RxReadbackUtcMilliseconds)||
     sample<before.RxReadbackUtcMilliseconds||sample>after.RxReadbackUtcMilliseconds||
     after.RxReadbackUtcMilliseconds-before.RxReadbackUtcMilliseconds>15000||
     before.RxMode!==after.RxMode||before.Epoch!==after.Epoch||before.ActualPtt||after.ActualPtt||
     before.ActiveTransactionId||after.ActiveTransactionId||before.RxFrequencyHz<=0||after.RxFrequencyHz<=0||
     Math.abs(after.RxFrequencyHz-before.RxFrequencyHz)>Math.max(5,Math.abs(offset)*.25))
    throw new Error('No coherent CAT reference for SSTV sample; retry with fresh sync.');
  const rf=before.RxFrequencyHz+sign*offset;
  if(!Number.isFinite(rf)||rf<=0)throw new Error('Invalid RF sample.');
  return {rf,sample:Math.round(sample)};
}
