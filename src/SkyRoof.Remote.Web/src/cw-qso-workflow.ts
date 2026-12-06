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

