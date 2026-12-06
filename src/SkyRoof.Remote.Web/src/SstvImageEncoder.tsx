import { useEffect, useRef, useState } from 'react';
import { SstvImageCanvas, type SstvMode, type Caption } from './SstvImageCanvas';
import { SstvLibraryPanel } from './SstvLibraryPanel';
import { SstvGraphicsEditor } from './SstvGraphicsEditor';
import type { Graphic } from './sstvGraphics';
import type { SstvTemplate } from './sstvLibrary';

const initialLayers = (): Caption[] => Array.from({ length: 8 }, (_, i) =>
  ({ text: '', x: 4, y: 4 + i * 11, size: 6, color: '#ffffff' }));

export function SstvImageEncoder({ available, txBusy, onEncoded, receivedMode = '' }: {
  available: boolean; txBusy: boolean; onEncoded: (file: File, raster: { mode: SstvMode; clockPpm: number }) => void; receivedMode?: string;
}) {
  const [modes, setModes] = useState<SstvMode[]>([]);
  const [modeName, setModeName] = useState('');
  const [image, setImage] = useState<File | null>(null);
  const [layers, setLayers] = useState(initialLayers);
  const [graphics,setGraphics] = useState<Graphic[]>([]);
  const [layer, setLayer] = useState(0);
  const [style, setStyle] = useState('经典呼号');
  const [call, setCall] = useState('');
  const [cw, setCw] = useState(false);
  const [fsk, setFsk] = useState(false);
  const [followRx, setFollowRx] = useState(false);
  const [clockPpm, setClockPpm] = useState(0);
  const [level, setLevel] = useState(100);
  const [status, setStatus] = useState('');
  const [wavUrl, setWavUrl] = useState('');
  const [busy, setBusy] = useState(false);
  const [previewReady, setPreviewReady] = useState(false);
  const canvas = useRef<HTMLCanvasElement>(null);
  const pending = useRef<AbortController | null>(null);
  const mode = modes.find(item => item.name === modeName);
  useEffect(() => () => pending.current?.abort(), []);
  useEffect(() => {
    if (followRx && !txBusy && !busy && modes.some(m => m.name === receivedMode)) setModeName(receivedMode);
  }, [followRx, receivedMode, txBusy, busy, modes]);
  useEffect(() => { if (!available) pending.current?.abort(); }, [available]);
  useEffect(() => () => { if (wavUrl) URL.revokeObjectURL(wavUrl); }, [wavUrl]);

  async function loadModes() {
    try {
      const response = await fetch('/api/v1/dsp/sstv/modes');
      if (!response.ok) throw new Error(await response.text());
      const next: SstvMode[] = await response.json();
      setModes(next); setModeName(old => next.some(m => m.name === old) ? old : next[0]?.name ?? '');
      setStatus(next.length + ' native SSTV encoder modes');
    } catch (error) { setStatus(String(error)); }
  }

  function updateLayer(change: Partial<Caption>) {
    setLayers(old => old.map((item, i) => i === layer ? { ...item, ...change } : item));
  }

  function applyTemplate(template: SstvTemplate) {
    setModeName(template.modeName);
    setStyle(template.style ?? '经典呼号');
    setPreviewReady(false);
    setLayers(template.layers);
    setGraphics(template.graphics ?? []);
    setCall(template.call);
    setCw(template.cw);
    setFsk(template.fsk);
    setLayer(0);
  }

  async function encode() {
    const target = canvas.current;
    if (!target || !mode || !available || !previewReady || pending.current) return;
    const controller = new AbortController(); pending.current = controller; setBusy(true);
    try {
      const png = await new Promise<Blob>((resolve, reject) =>
        target.toBlob(blob => blob ? resolve(blob) : reject(new Error('PNG rendering failed')), 'image/png'));
      const query = new URLSearchParams({ mode: mode.name, callsign: call, cw: String(cw), fsk: String(fsk), clockPpm: String(clockPpm), level: String(level / 100) });
      setStatus('Encoding on Station DSP (no TX)…');
      const response = await fetch('/api/v1/dsp/sstv/encode?' + query, {
        method: 'POST', headers: { 'Content-Type': 'image/png' }, body: png, signal: controller.signal
      });
      if (!response.ok) throw new Error(await response.text());
      const file = new File([await response.blob()], 'sstv-' + mode.name + '.wav', { type: 'audio/wav' });
      setWavUrl(URL.createObjectURL(file)); onEncoded(file, { mode, clockPpm });
      setStatus('WAV ready. Preview, download or explicitly transmit the selected WAV.');
    } catch (error) { setStatus(controller.signal.aborted ? 'Encoding cancelled' : String(error)); }
    finally { pending.current = null; setBusy(false); }
  }

  return <details open><summary>IMAGE ENCODER · STATION DSP</summary>
    <fieldset disabled={!available || txBusy || busy}>
      <button type="button" onClick={() => void loadModes()}>LOAD SSTV MODES</button>
      <label>Encode mode<select value={modeName} onChange={e => setModeName(e.target.value)}>
        {modes.map(item => <option key={item.name} value={item.name}>{item.name} · {item.width}×{item.height}</option>)}
      </select></label>
      <label><input type="checkbox" checked={followRx} onChange={e => setFollowRx(e.target.checked)} />Follow received mode</label>
      <label>TX clock ppm<input type="number" min={-1000} max={1000} value={clockPpm} onChange={e => setClockPpm(Number(e.target.value))} /></label>
      <label>TX level %<input type="number" min={0} max={100} value={level} onChange={e => setLevel(Number(e.target.value))} /></label>
      <label>Source picture<input type="file" accept="image/*" onChange={e => { setPreviewReady(false); setImage(e.target.files?.[0] ?? null); }} /></label>
      <SstvLibraryPanel image={previewReady ? image : null} template={{ modeName, layers, call, cw, fsk, style, graphics }}
        onPicture={file => { setPreviewReady(false); setImage(file); }} onTemplate={applyTemplate} />
      <SstvImageCanvas canvas={canvas} image={image} mode={mode} layers={layers} graphics={graphics} style={style} onReady={setPreviewReady} onError={setStatus} />
      <SstvGraphicsEditor layers={graphics} onChange={setGraphics} picture={image} />
      <label>Picture style<select value={style} onChange={e => setStyle(e.target.value)}>
        {["经典呼号", "QSL 卡片", "卫星横幅", "纯图片"].map(item => <option key={item}>{item}</option>)}
      </select></label>
      <label>Text layer<select value={layer} onChange={e => setLayer(Number(e.target.value))}>
        {layers.map((_, i) => <option key={i} value={i}>Layer {i + 1}</option>)}
      </select></label>
      <label>Caption<input value={layers[layer].text} onChange={e => updateLayer({ text: e.target.value })} /></label>
      <label>X %<input type="number" min={0} max={99} value={layers[layer].x} onChange={e => updateLayer({ x: Number(e.target.value) })} /></label>
      <label>Y %<input type="number" min={0} max={99} value={layers[layer].y} onChange={e => updateLayer({ y: Number(e.target.value) })} /></label>
      <label>Size %<input type="number" min={2} max={25} value={layers[layer].size} onChange={e => updateLayer({ size: Number(e.target.value) })} /></label>
      <label>Text color<input type="color" value={layers[layer].color} onChange={e => updateLayer({ color: e.target.value })} /></label>
      <label>Text opacity (0–255)<input type="range" min={0} max={255} value={layers[layer].opacity ?? 255} onChange={e => updateLayer({ opacity: Number(e.target.value) })} /></label>
      <label>ID callsign<input value={call} onChange={e => setCall(e.target.value)} /></label>
      <label><input type="checkbox" checked={cw} onChange={e => setCw(e.target.checked)} />CW ID</label>
      <label><input type="checkbox" checked={fsk} onChange={e => setFsk(e.target.checked)} />FSK ID</label>
      <button type="button" disabled={!mode || !image || !previewReady || Math.abs(clockPpm) > 1000 || level < 0 || level > 100} onClick={() => void encode()}>ENCODE PICTURE</button>
    </fieldset>
    <button type="button" disabled={!busy} onClick={() => pending.current?.abort()}>CANCEL ENCODE</button>
    <p role="status">{status}</p>
    {wavUrl && <><audio controls src={wavUrl} /><a href={wavUrl} download="sstv.wav">DOWNLOAD WAV</a></>}
  </details>;
}
