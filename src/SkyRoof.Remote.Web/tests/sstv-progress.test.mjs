import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import ts from 'typescript';

const source = await readFile(new URL('../src/sstvProgress.ts', import.meta.url), 'utf8');
const compiled = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.ESNext,
  target: ts.ScriptTarget.ES2022 }, reportDiagnostics: true });
assert.deepEqual(compiled.diagnostics, []);
const { formatSstvProgress } = await import('data:text/javascript;base64,' + Buffer.from(compiled.outputText).toString('base64'));
const mode = { name: 'PD-test', width: 320, height: 256, headerMs: 910, lineMs: 400, lines: 128 };
const progress = { state: 'playing', playbackBackend: 'station-wasapi', sourceSamples: 3000000, processedSourceSamples: 0 };

test('VIS time does not increment raster rows; PD scans advance two rows', () => {
  const raster = { mode, clockPpm: 0 };
  assert.match(formatSstvProgress({...progress, processedSourceSamples: 43679}, raster), /0\/256 rows$/);
  assert.match(formatSstvProgress({...progress, processedSourceSamples: 62880}, raster), /2\/256 rows$/);
  assert.match(formatSstvProgress({...progress, processedSourceSamples: 3000000}, raster), /256\/256 rows$/);
});
test('ppm scales actual waveform time and external WAV never guesses image dimensions', () => {
  assert.match(formatSstvProgress({...progress, processedSourceSamples: 62880}, { mode, clockPpm: 1000 }), /0\/256 rows$/);
  assert.match(formatSstvProgress({...progress, processedSourceSamples: 63000}, { mode, clockPpm: 1000 }), /2\/256 rows$/);
  assert.equal(formatSstvProgress({...progress, state:'preparing'}, null), 'Station preparing sealed waveform');
  assert.doesNotMatch(formatSstvProgress({...progress, playbackBackend: 'native-icom'}, null), /rows/);
  assert.match(formatSstvProgress({...progress, playbackBackend: 'native-icom'}, null), /submitted LAN AF/);
});
