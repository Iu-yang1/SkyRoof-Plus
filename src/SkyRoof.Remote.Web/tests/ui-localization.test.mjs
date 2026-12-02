import assert from 'node:assert/strict';
import { readdir, readFile } from 'node:fs/promises';
import test from 'node:test';
import ts from 'typescript';
import { loadConfigFromFile } from 'vite';

test('presentation transform preserves protocol values and parses every Web TSX file', async () => {
  const config = await loadConfigFromFile({ command: 'build', mode: 'test' }, 'vite.config.ts');
  const plugin = config.config.plugins.find(p => p?.name === 'skyroof-ui-localization');
  assert.ok(plugin);
  const fixture = `export function Panel({status, mode, message, enabled}: Props) {
    return <><label>Mode<select aria-label="Open workspace panel" value={mode}>
      <option>Off</option><option value="RX">RX</option></select></label>
      {enabled ? <button onClick={() => send('STOP')}>SAVE</button> : <button>STOP</button>}
      <span>{status}</span><div>{message}</div></>;
  }`;
  const result = plugin.transform(fixture, '/fixture/src/Panel.tsx').code;
  assert.match(result, /value="Off"/);
  assert.match(result, /send\('STOP'\)/);
  assert.match(result, /\{message\}/);
  assert.match(result, /__skyroofUiStatus\(status\)/);
  assert.match(result, /__skyroofUiText\("SAVE"\)/);
  let count = 0;
  for (const file of await readdir('src')) {
    if (!file.endsWith('.tsx')) continue;
    const original = await readFile('src/' + file, 'utf8');
    const transformed = plugin.transform(original, '/fixture/src/' + file)?.code ?? original;
    const parsed = ts.transpileModule(transformed, {
      fileName: file, reportDiagnostics: true,
      compilerOptions: { jsx: ts.JsxEmit.ReactJSX, target: ts.ScriptTarget.ES2022 }
    });
    assert.deepEqual(parsed.diagnostics, [], file);
    count++;
  }
  assert.ok(count >= 50, 'all Web panels must be scanned');
});
