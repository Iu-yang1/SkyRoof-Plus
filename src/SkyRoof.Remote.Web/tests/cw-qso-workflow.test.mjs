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
