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
