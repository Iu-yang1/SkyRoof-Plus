import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import ts from 'typescript';

const source = await readFile(new URL('../src/cw-qso-workflow.ts', import.meta.url), 'utf8');
const compiled = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.ESNext,
  target: ts.ScriptTarget.ES2022 }, reportDiagnostics: true });
assert.deepEqual(compiled.diagnostics, []);
const workflow = await import('data:text/javascript;base64,' + Buffer.from(compiled.outputText).toString('base64'));
const fields = { call: 'K1ABC', myCall: 'BG5JSU', sent: '5NN', received: '579' };

test('CW macro expansion matches Desktop and preserves hardware message limit', () => {
  assert.equal(workflow.expandCwTemplate('{CALL} DE {MYCALL} {RST}', fields), 'K1ABC DE BG5JSU 5NN');
  assert.throws(() => workflow.expandCwTemplate('{CALL}', {...fields, call:''}));
  assert.throws(() => workflow.expandCwTemplate('{UNKNOWN}', fields));
  assert.throws(() => workflow.expandCwTemplate('{MYCALL} '.repeat(5), fields));
  assert.throws(() => workflow.validateCwText('CQ\nTEST'));
});
test('ESM preparation is pure; review is not a transmit command', () => {
  assert.equal(workflow.prepareCwStep('Report', fields), 'K1ABC 5NN 5NN K');
  assert.equal(workflow.nextCwStep('Report'), 'Confirm');
  assert.equal(workflow.nextCwStep('Confirm'), 'Review');
  assert.throws(() => workflow.prepareCwStep('Review', fields));
});

const metadata = { id:'0123456789abcdef0123456789abcdef', utc:'2026-12-06T04:00:00',
  band:'2m', satellite:'RS-44', txMHz:'145.96', rxMHz:'435.66', myGrid:'ol79wq' };
test('CW log review produces existing Station save DTO with normalized ADIF reports', () => {
  const result = workflow.buildCwLogRecord(fields, metadata);
  assert.deepEqual(result, { id:metadata.id, utcMilliseconds:String(Date.parse(metadata.utc+'Z')),
    call:'K1ABC', stationCall:'BG5JSU', mode:'CW', band:'2m', sent:'599', received:'579',
    satellite:'RS-44', propagation:'SAT', myGrid:'OL79WQ', txHz:'145960000', rxHz:'435660000' });
  assert.deepEqual(workflow.buildCwLogRecord(fields, metadata), result);
  assert.deepEqual(workflow.buildCwLogRecord(fields, {...metadata, utc:'2026-12-06T04:00'}), result);
  const terrestrial = workflow.buildCwLogRecord({...fields, received:''}, {...metadata, satellite:'', txMHz:'', rxMHz:''});
  assert.equal(terrestrial.propagation, ''); assert.equal(terrestrial.received, ''); assert.equal(terrestrial.txHz, '0');
});
test('CW review rejects invalid identity, RST, UTC, band and RF before save', () => {
  for (const invalid of [{band:''},{utc:'2026-02-30T00:00:00'},{txMHz:'-1'},{rxMHz:'Infinity'},{id:'invalid'}])
    assert.throws(() => workflow.buildCwLogRecord(fields, {...metadata,...invalid}));
  assert.throws(() => workflow.buildCwLogRecord({...fields, call:''}, metadata));
  assert.throws(() => workflow.buildCwLogRecord({...fields, received:'699'}, metadata));
});

test('CW RF observation uses real readback epoch and configured CW-R sign', () => {
  const before = {RxFrequencyHz:145900000,RxReadbackUtcMilliseconds:1000,RxMode:'CW',ActualPtt:false,ActiveTransactionId:'',Epoch:4};
  const after = {...before,RxReadbackUtcMilliseconds:1200};
  assert.equal(workflow.cwSampleRf(750,600,1,1100,before,after),145900150);
  assert.equal(workflow.cwSampleRf(750,600,-1,1100,before,after),145899850);
  assert.equal(workflow.cwSampleRf(750,600,1,1100,{...before,RxMode:'CWR'},{...after,RxMode:'CWR'}),145899850);
  assert.throws(()=>workflow.cwSampleRf(750,600,1,900,before,after));
  assert.throws(()=>workflow.cwSampleRf(750,600,1,1100,before,{...after,RxFrequencyHz:145900200}));
  assert.throws(()=>workflow.cwSampleRf(750,600,1,1100,before,{...after,ActualPtt:true}));
});

test('CW accepted TX snapshot uses hardware TX band and matching tracking readback',()=>{
 const utc=Date.parse('2026-12-06T04:00:00Z');
 const receipt={acceptedUtcMilliseconds:utc,actualTxFrequencyHz:435650000};
 const job={Running:true,Latest:{NoradNumber:12345,UtcUnixMilliseconds:utc,CatApplied:true,ActualRxHz:145900000,ActualTxHz:435650000}};
 const snap=workflow.cwRadioSnapshot('unused',receipt,job);
 assert.equal(snap.band,'70cm');assert.equal(snap.txMHz,'435.65');assert.equal(snap.rxMHz,'145.9');assert.equal(snap.norad,12345);
 assert.equal(workflow.cwRadioSnapshot('unused',receipt,{...job,Latest:{...job.Latest,UtcUnixMilliseconds:utc-4000}}).norad,undefined);
 assert.equal(workflow.cwRadioSnapshot('fallback',{},job).band,'');
});

test('review recovery retains exact pending record and is detached from new QSO generation',()=>{
 const d=workflow.newCwReview(fields,7,null,metadata.id,'2026-12-06T04:00:00Z');
 const attempt=workflow.buildCwLogRecord(fields,metadata);
 const restored=workflow.restoreCwReview(JSON.stringify({...d,attempt}));
 assert.deepEqual(restored.attempt,attempt);assert.equal(restored.generation,-1);
 assert.equal(workflow.restoreCwReview('bad'),null);
});
