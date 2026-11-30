type Wav = { dataOffset: number; dataBytes: number; channels: number; blockAlign: number };

async function view(file: File, offset: number, length: number) {
  return new DataView(await file.slice(offset, offset + length).arrayBuffer());
}
function tag(data: DataView, offset: number) {
  return String.fromCharCode(...[0, 1, 2, 3].map(i => data.getUint8(offset + i)));
}

export async function inspectWav(file: File): Promise<Wav> {
  if (file.size < 44) throw new Error('Incomplete WAV');
  const header = await view(file, 0, 12);
  if (tag(header, 0) !== 'RIFF' || tag(header, 8) !== 'WAVE') throw new Error('Choose RIFF/WAVE PCM16');
  const end = header.getUint32(4, true) + 8;
  if (end > file.size) throw new Error('Truncated WAV');
  let channels = 0, blockAlign = 0, dataOffset = 0, dataBytes = 0;
  for (let offset = 12; offset + 8 <= end;) {
    const chunk = await view(file, offset, 8);
    const size = chunk.getUint32(4, true), start = offset + 8;
    if (start + size > end) throw new Error('Truncated WAV chunk');
    if (tag(chunk, 0) === 'fmt ') {
      if (size < 16) throw new Error('Invalid WAV format chunk');
      const fmt = await view(file, start, 16);
      channels = fmt.getUint16(2, true);
      blockAlign = fmt.getUint16(12, true);
      if (fmt.getUint16(0, true) !== 1 || fmt.getUint32(4, true) !== 48000 ||
          fmt.getUint16(14, true) !== 16 || channels < 1 || blockAlign !== channels * 2)
        throw new Error('Choose a 48 kHz PCM16 AF WAV');
    }
    if (tag(chunk, 0) === 'data') { dataOffset = start; dataBytes = size; }
    if (channels && dataOffset) break;
    offset = start + size + (size % 2);
  }
  if (!channels || !dataOffset) throw new Error('Missing WAV format or data');
  return { dataOffset, dataBytes, channels, blockAlign };
}

export async function wavSlot(file: File, wav: Wav, seconds: number, channel: number, samples: number): Promise<Blob> {
  const start = Math.round(seconds * 48000) * wav.blockAlign;
  const length = samples * wav.blockAlign;
  if (!Number.isSafeInteger(start) || start < 0 || start + length > wav.dataBytes ||
      channel < 0 || channel >= wav.channels)
    throw new Error('Incomplete WAV slot or unavailable channel');
  const source = file.slice(wav.dataOffset + start, wav.dataOffset + start + length);
  if (wav.channels === 1) return source;
  const interleaved = new Uint8Array(await source.arrayBuffer()), mono = new Uint8Array(samples * 2);
  for (let i = 0; i < samples; i++) {
    const index = i * wav.blockAlign + channel * 2;
    mono[i * 2] = interleaved[index];
    mono[i * 2 + 1] = interleaved[index + 1];
  }
  return new Blob([mono]);
}
