export function createSstvTuneWav(hz: number, seconds: number): File {
  if (!Number.isFinite(hz) || hz < 300 || hz > 3000 || !Number.isFinite(seconds) || seconds < 1 || seconds > 540)
    throw new Error('Invalid SSTV tune tone');
  const rate = 48000;
  const count = Math.round(seconds * rate);
  const buffer = new ArrayBuffer(44 + count * 2);
  const view = new DataView(buffer);
  function tag(at: number, text: string) { for (let i = 0; i < text.length; i++) view.setUint8(at + i, text.charCodeAt(i)); }
  tag(0, 'RIFF'); view.setUint32(4, buffer.byteLength - 8, true); tag(8, 'WAVE');
  tag(12, 'fmt '); view.setUint32(16, 16, true); view.setUint16(20, 1, true);
  view.setUint16(22, 1, true); view.setUint32(24, rate, true); view.setUint32(28, rate * 2, true);
  view.setUint16(32, 2, true); view.setUint16(34, 16, true); tag(36, 'data'); view.setUint32(40, count * 2, true);
  for (let n = 0; n < count; n++) {
    const envelope = Math.sin(Math.PI / 2 * Math.min(1, n / 240, (count - n - 1) / 240));
    view.setInt16(44 + n * 2, Math.round(24575 * envelope * Math.sin(2 * Math.PI * hz * n / rate)), true);
  }
  return new File([buffer], 'sstv-tune-' + hz + '.wav', { type: 'audio/wav' });
}
