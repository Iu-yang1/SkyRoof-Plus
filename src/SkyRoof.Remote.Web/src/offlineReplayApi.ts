export type ReplayInput = {
  recordingId: string; stationRecording: string; format: string; sampleRate: number;
  bigEndian: boolean; swapIq: boolean; metadataJson?: string;
};
export type ReplayInfo = { input?: ReplayInput; sampleCount: string; sampleRate: number; metadataJson?: string };
export type ReplayJob = {
  attemptId: string; sessionId: string; recordingId: string; state: string; detail?: string; startedUtc?:string; appliedOffsetHz?:number; tuningBasis?:string;
  firstSample?: string; samplesConsumed?: string; endSample?: string; sampleRate: number; satellite?: string; sourceReadSamples?: string; sharedCacheHitSamples?: string;
};
export type ReplayKnot = { sampleIndex: number; offsetHz: number };
export type ReplaySpectrum = {
  sampleRate: number; fftSize: number; rows?: { firstSample?: string; endSample: string; dbfs: number[] }[];
};
export type ReplayResult = {
  hex?: string; crcValid?: boolean | null; recordingSeconds?: number; capturedUtc?: string;
  frameIndex?: number; payloadStatus?: string; parserId?: string; parserVersion?: string; protocolVersion?: string; packetLayout?: string; packetType?: number | null;
  framing?: string; snrDb?: number; cfoHz?: number; note?: string; fields?: {name: string; value: string; fieldId?: string; source?: string; unit?: string | null; numericValue?: number | null; rawValue?: string | null; bitOffset?: number | null; bitLength?: number | null; bitSpans?: {bitOffset:number;bitLength:number}[]}[];
  file?: string; label?: string; contiguous?: string; partial?: string; received?: number; expected?: number;
  complete?: boolean; aricaMessage?: unknown;
};
export const replayBase = '/api/v1/telemetry-replay';

export async function replayApi<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(replayBase + path, { ...init, credentials: 'include' });
  if (!response.ok) throw new Error(await response.text() || 'Replay HTTP ' + response.status);
  return await response.json() as T;
}

export function replayJson(body: unknown, signal?: AbortSignal): RequestInit {
  return { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal };
}

export function newRecordingId(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
}

export async function uploadReplay(file: File, id: string, progress: (bytes: number) => void, signal: AbortSignal) {
  let offset = 0;
  do {
    const end = Math.min(file.size, offset + 1024 * 1024);
    const receipt = await replayApi<{ receivedBytes?: string; complete?: boolean }>(
      '/recordings/' + id + '?offset=' + offset + '&total=' + file.size,
      { method: 'PUT', body: file.slice(offset, end), signal });
    const received = Number(receipt.receivedBytes ?? 0);
    if (received <= offset || received > file.size) throw new Error('Invalid recording upload receipt.');
    offset = received;
    progress(offset);
    if (receipt.complete) return;
  } while (offset < file.size);
}

export function artifactUrl(attempt: string, name: string): string {
  return replayBase + '/jobs/' + encodeURIComponent(attempt) + '/artifact/' + encodeURIComponent(name);
}
