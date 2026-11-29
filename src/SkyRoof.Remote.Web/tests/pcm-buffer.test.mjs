import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import assert from 'node:assert/strict';
import { test } from 'node:test';

function player() {
  let Processor;
  runInNewContext(readFileSync(new URL('../public/pcm-player.worklet.js', import.meta.url), 'utf8'), {
    AudioWorkletProcessor: class { port = { postMessage() {} }; },
    registerProcessor: (_, type) => { Processor = type; }
  });
  return new Processor();
}
function feed(p, n = 960, epoch = 1, value = 0.25) {
  p.port.onmessage({ data: { kind: 'samples', epoch, channels: 1, samples: new Float32Array(n).fill(value) } });
}
function play(p, frames = 128) {
  const left = new Float32Array(frames);
  const right = new Float32Array(frames);
  p.process([], [[left, right]]);
  return left;
}

test('adaptive re-prime, bounded latency, epoch isolation and recovery', () => {
  const p = player();
  feed(p); feed(p);
  assert.equal(play(p)[0], 0);
  feed(p);
  assert.equal(play(p)[0], 0.25);
  play(p, 3000);
  assert.equal(p.underruns, 1);
  assert.equal(p.targetFrames, 3840);
  feed(p); feed(p); feed(p);
  assert.equal(play(p)[0], 0);
  feed(p);
  assert.equal(play(p)[0], 0.25);
  for (let i = 0; i < 100; i++) feed(p);
  assert.ok(p.queuedFrames <= 9600);
  assert.ok(p.droppedFrames > 0);
  feed(p, 960, 2, 0.5);
  assert.equal(play(p)[0], 0);
  feed(p, 960, 2, 0.5); feed(p, 960, 2, 0.5); feed(p, 960, 2, 0.5);
  assert.equal(play(p)[0], 0.5);
  for (let i = 0; i < 510; i++) { play(p, 960); feed(p, 960, 2, 0.5); }
  assert.equal(p.targetFrames, 2880);
});
