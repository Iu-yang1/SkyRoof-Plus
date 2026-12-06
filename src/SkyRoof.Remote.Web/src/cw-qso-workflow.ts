export type CwFields = { call: string; myCall: string; sent: string; received: string };
export type CwStep = 'CQ' | 'Call' | 'Report' | 'Confirm' | 'Review';
export const cwSteps: CwStep[] = ['CQ', 'Call', 'Report', 'Confirm', 'Review'];
const templates: Record<Exclude<CwStep, 'Review'>, string> = {
  CQ: 'CQ CQ DE {MYCALL} K', Call: '{CALL} DE {MYCALL} K',
  Report: '{CALL} {RST} {RST} K', Confirm: '{CALL} R TU 73'
};
export const validCall = (text: string) => /^(?=[A-Z0-9/]{3,15}$)(?=.*[A-Z])(?=.*[0-9])[A-Z0-9]+(?:\/[A-Z0-9]+)*$/.test(text);
const validRst = (text: string) => /^[1-5][1-9N][1-9N]$/.test(text);
export function validateCwText(text: string) {
  if (!text.trim() || text.length > 30 || !/^[A-Z0-9 /?.\-,:'()=+"@^]+$/.test(text))
    throw new Error('CW requires 1–30 keyer-supported characters.');
  return text;
}
export function expandCwTemplate(template: string, fields: CwFields) {
  if (template.length > 128) throw new Error('CW macro template exceeds 128 characters.');
  return validateCwText(template.trim().toUpperCase().replace(/\{([A-Z_]+)\}/g, (_, token: string) => {
    const values: Record<string, string> = { CALL: fields.call, MYCALL: fields.myCall,
      RST: fields.sent, RST_SENT: fields.sent, RST_RCVD: fields.received };
    const value = values[token]?.trim().toUpperCase();
    if (!value || !(token === 'CALL' || token === 'MYCALL' ? validCall(value) : validRst(value)))
      throw new Error('Set a valid ' + token + ' before loading this macro.');
    return value;
  }));
}
export function prepareCwStep(step: CwStep, fields: CwFields) {
  if (step === 'Review') throw new Error('Review the QSO; no message is generated.');
  return expandCwTemplate(templates[step], fields);
}
export const nextCwStep = (step: CwStep): CwStep => step === 'Call' ? 'Report' :
  step === 'Report' ? 'Confirm' : step === 'Confirm' ? 'Review' : step;


export type CwLogMetadata = {
  id: string; utc: string; band: string; satellite: string;
  txMHz: string; rxMHz: string; myGrid: string;
};

export function buildCwLogRecord(fields: CwFields, metadata: CwLogMetadata) {
  const call = fields.call.trim().toUpperCase(), stationCall = fields.myCall.trim().toUpperCase();
  const sent = fields.sent.trim().toUpperCase(), received = fields.received.trim().toUpperCase();
  const band = metadata.band.trim().toLowerCase(), satellite = metadata.satellite.trim().toUpperCase();
  const utcText = metadata.utc.length === 16 ? metadata.utc + ':00' : metadata.utc;
  const utc = Date.parse(utcText + 'Z');
  if (!validCall(call) || !validCall(stationCall)) throw new Error('Enter both valid callsigns.');
  if ((sent && !validRst(sent)) || (received && !validRst(received))) throw new Error('Check RST (599 or 5NN); unknown reports may be blank.');
  if (!/^[0-9a-f]{32}$/.test(metadata.id) || !Number.isFinite(utc) || utc <= 0 ||
      !band || new Date(utc).toISOString().slice(0,19) !== utcText)
    throw new Error('Confirm UTC (including seconds), band and QSO identity.');
  function hz(mhz: string) {
    const value = Math.round(Number(mhz) * 1e6);
    if (!Number.isSafeInteger(value) || value < 0) throw new Error('Invalid RF frequency.');
    return String(value);
  }
  return { id: metadata.id, utcMilliseconds: String(utc), call, stationCall, mode: 'CW', band,
    sent: sent.replaceAll('N', '9'), received: received.replaceAll('N', '9'),
    satellite, propagation: satellite ? 'SAT' : '', myGrid: metadata.myGrid.trim().toUpperCase(),
    txHz: hz(metadata.txMHz), rxHz: hz(metadata.rxMHz) };
}

export type CwCatCoordinate = {
  RxFrequencyHz: number; RxReadbackUtcMilliseconds: number; RxMode: string;
  ActualPtt: boolean; ActiveTransactionId: string; Epoch: number;
};
export function cwSampleRf(af:number,pitch:number,normalSide:number,sample:number,before:CwCatCoordinate,after:CwCatCoordinate) {
  const mode=before.RxMode.toUpperCase();
  const sign=mode==='CW'?normalSide:['CWR','CW-R'].includes(mode)?-normalSide:0;
  if(![1,-1].includes(normalSide)||!sign||!Number.isFinite(af)||af<=0||!Number.isFinite(pitch)||pitch<=0||
     !Number.isFinite(sample)||!Number.isFinite(before.RxReadbackUtcMilliseconds)||!Number.isFinite(after.RxReadbackUtcMilliseconds)||
     sample<before.RxReadbackUtcMilliseconds||sample>after.RxReadbackUtcMilliseconds||
     before.RxMode!==after.RxMode||before.Epoch!==after.Epoch||before.ActualPtt||after.ActualPtt||
     before.ActiveTransactionId||after.ActiveTransactionId||before.RxFrequencyHz<=0||after.RxFrequencyHz<=0)
    throw new Error('No coherent CAT reference for this CW sample.');
  const uncertainty=Math.abs(after.RxFrequencyHz-before.RxFrequencyHz);
  if(!Number.isFinite(uncertainty)||uncertainty>Math.max(5,Math.abs(af-pitch)*.25))
    throw new Error('CAT transition during CW sample; try again after a fresh observation.');
  const rf=before.RxFrequencyHz+sign*(af-pitch);
  if(!Number.isFinite(rf)||rf<=0)throw new Error('Invalid CW sample RF.');
  return rf;
}

export type CwRadioSnapshot = { utc: string; band: string; satellite: string; txMHz: string; rxMHz: string; norad?: number };
const amateurBands: [number,number,string][] = [[1.8,2,'160m'],[3.5,4,'80m'],[5.06,5.45,'60m'],[7,7.3,'40m'],[10.1,10.15,'30m'],[14,14.35,'20m'],[18.068,18.168,'17m'],[21,21.45,'15m'],[24.89,24.99,'12m'],[28,29.7,'10m'],[50,54,'6m'],[70,71,'4m'],[144,148,'2m'],[222,225,'1.25m'],[420,450,'70cm'],[902,928,'33cm'],[1240,1300,'23cm'],[2300,2450,'13cm'],[3300,3500,'9cm'],[5650,5925,'6cm'],[10000,10500,'3cm']];
export function cwTxBand(hz: number) { return amateurBands.find(([lo,hi]) => hz >= lo*1e6 && hz <= hi*1e6)?.[2] ?? ''; }
export type CwTrackingSnapshot = { Running: boolean; Latest?: { NoradNumber: number; UtcUnixMilliseconds: number; CatApplied: boolean; ActualRxHz: number; ActualTxHz: number; CelestialTarget?: string } | null };
export function cwRadioSnapshot(started: string, receipt: { acceptedUtcMilliseconds?: number; actualTxFrequencyHz?: number }, job: CwTrackingSnapshot | null): CwRadioSnapshot {
  const accepted = Number(receipt.acceptedUtcMilliseconds), tx = Number(receipt.actualTxFrequencyHz);
  const utc = Number.isFinite(accepted) && accepted > 0 ? new Date(accepted).toISOString() : started;
  const latest = job?.Latest;
  const matched = job?.Running && latest?.CatApplied && !latest.CelestialTarget && latest.NoradNumber > 0 &&
    Math.abs(Date.parse(utc)-latest.UtcUnixMilliseconds) <= 3000 && tx > 0 && Math.abs(tx-latest.ActualTxHz) <= 1000;
  return { utc, band:cwTxBand(tx), satellite:'', txMHz:tx>0?String(tx/1e6):'',
    rxMHz:matched && latest.ActualRxHz>0?String(latest.ActualRxHz/1e6):'', norad:matched?latest.NoradNumber:undefined };
}
export const cwRecordId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2,'0')).join('');

export type CwReviewDraft = { fields: CwFields; utc: string; generation: number; id: string; band: string; satellite: string; txMHz: string; rxMHz: string; myGrid: string; norad?: number; attempt: ReturnType<typeof buildCwLogRecord> | null; saved: boolean };
export function newCwReview(fields:CwFields, generation:number, snapshot:CwRadioSnapshot|null, id:string, now:string):CwReviewDraft {
  return { fields:{...fields}, generation, id, utc:snapshot?.utc ?? now, band:snapshot?.band ?? '', satellite:snapshot?.satellite ?? '',
    txMHz:snapshot?.txMHz ?? '',rxMHz:snapshot?.rxMHz ?? '',myGrid:'',norad:snapshot?.norad,attempt:null,saved:false };
}
export function restoreCwReview(raw:string|null):CwReviewDraft|null {
  if (!raw) return null;
  try {
    const d=JSON.parse(raw) as CwReviewDraft;
    return d && /^[0-9a-f]{32}$/.test(d.id) && d.fields && typeof d.utc==='string' && (!d.attempt || d.attempt.id===d.id) ? {...d,generation:-1} : null;
  } catch { return null; }
}
