import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import ts from 'typescript';

async function load(name) {
  const source = await readFile(new URL('../src/'+name+'.ts', import.meta.url), 'utf8');
  const compiled = ts.transpileModule(source, {compilerOptions:{module:ts.ModuleKind.ESNext,target:ts.ScriptTarget.ES2022},reportDiagnostics:true});
  assert.deepEqual(compiled.diagnostics, []);
  return import('data:text/javascript;base64,'+Buffer.from(compiled.outputText).toString('base64'));
}
const {graphicDefaults,validateGraphics,keyedAlpha}=await load('sstvGraphics');
const {sstvSampleRf}=await load('sstvRfTune');

test('optional graphics preserve old templates and reject invalid geometry',()=>{
  validateGraphics(undefined);
  validateGraphics([graphicDefaults('rectangle'),graphicDefaults('ellipse'),graphicDefaults('line')]);
  assert.throws(()=>validateGraphics([{...graphicDefaults('line'),width:NaN}]));
  assert.throws(()=>validateGraphics([graphicDefaults('image')]));
});
test('RGB color key includes tolerance and preserves unmatched source alpha',()=>{
  assert.equal(keyedAlpha(0,255,0,255,'#00ff00',0),0);
  assert.equal(keyedAlpha(7,248,7,128,'#00ff00',7),0);
  assert.equal(keyedAlpha(8,248,7,128,'#00ff00',7),128);
});
const obs={session:'rx',sampleIndex:'48000',sampleUtcMs:1750,rawOffsetHz:150};
const cat=(mode,utc)=>({RxMode:mode,RxFrequencyHz:435000000,RxReadbackUtcMilliseconds:utc,Epoch:1,ActualPtt:false,ActiveTransactionId:''});
test('timestamped sync uses USB/LSB sign and calibrated delay',()=>{
  assert.deepEqual(sstvSampleRf(obs,250,cat('USB',1000),cat('USB',2000)),{rf:435000150,sample:1500});
  assert.equal(sstvSampleRf(obs,250,cat('LSB',1000),cat('LSB',2000)).rf,434999850);
});
test('FM, stale samples, PTT and transaction changes cannot be interpreted as RF offsets',()=>{
  assert.throws(()=>sstvSampleRf(obs,0,cat('FM',1000),cat('FM',2000)));
  assert.throws(()=>sstvSampleRf(obs,0,cat('USB',1800),cat('USB',2000)));
  assert.throws(()=>sstvSampleRf(obs,0,cat('USB',1000),{...cat('USB',2000),ActualPtt:true}));
  assert.throws(()=>sstvSampleRf(obs,0,cat('USB',1000),{...cat('USB',2000),Epoch:2}));
});
