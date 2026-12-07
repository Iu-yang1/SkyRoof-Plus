export type Graphic = {
  kind: 'rectangle' | 'ellipse' | 'line' | 'image';
  x: number; y: number; width: number; height: number;
  color: string; opacity: number; stroke: number;
  keyColor?: string | null; keyTolerance: number; png?: string | null;
};
const hex = (v: unknown) => typeof v === 'string' && /^#[0-9a-f]{6}$/i.test(v);
const range = (v: number, lo: number, hi: number) => Number.isFinite(v) && v >= lo && v <= hi;
export function graphicDefaults(kind: Graphic['kind']): Graphic {
  return { kind, x: 10, y: 10, width: 25, height: 20, color: '#ffffff', opacity: 255,
    stroke: kind === 'line' ? 1 : 0, keyTolerance: 0 };
}
function pngBytes(png: string) {
  const bytes = Uint8Array.from(atob(png), c => c.charCodeAt(0));
  if (bytes.length < 24 || ![137,80,78,71,13,10,26,10].every((b,i) => bytes[i] === b))
    throw new Error('Invalid graphic PNG');
  const view = new DataView(bytes.buffer);
  if (!range(view.getUint32(16),1,320) || !range(view.getUint32(20),1,320)) throw new Error('Graphic PNG exceeds 320 px');
  return bytes;
}
export function validateGraphics(layers?: Graphic[] | null) {
  if (layers == null) return;
  if (!Array.isArray(layers) || layers.length > 16) throw new Error('At most 16 graphic layers');
  let bytes = 0;
  for (const g of layers) {
    if (!g || !['rectangle','ellipse','line','image'].includes(g.kind) ||
      !range(g.x,0,100) || !range(g.y,0,100) || !range(g.width,1,100) || !range(g.height,1,100) ||
      !range(g.stroke,0,10) || !hex(g.color) || !Number.isInteger(g.opacity) || !range(g.opacity,0,255) ||
      (g.keyColor != null && !hex(g.keyColor)) || !Number.isInteger(g.keyTolerance) || !range(g.keyTolerance,0,255))
      throw new Error('Invalid graphic geometry or color');
    if (g.kind === 'image') {
      if (typeof g.png !== 'string') throw new Error('Missing graphic PNG');
      bytes += pngBytes(g.png).length;
    } else if (g.png != null) throw new Error('Unexpected graphic PNG');
  }
  if (bytes > 1024 * 1024) throw new Error('Template picture layers exceed 1 MiB');
}
export async function captureGraphic(file: File): Promise<Graphic> {
  const bitmap = await createImageBitmap(file);
  const canvas = document.createElement('canvas');
  const scale = Math.min(1,320/bitmap.width,320/bitmap.height);
  canvas.width = Math.max(1, Math.round(bitmap.width * scale));
  canvas.height = Math.max(1, Math.round(bitmap.height * scale));
  try {
    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error('Canvas unavailable');
    ctx.drawImage(bitmap,0,0,canvas.width,canvas.height);
    return {...graphicDefaults('image'), png: canvas.toDataURL('image/png').split(',')[1]};
  } finally { bitmap.close(); }
}
export function keyedAlpha(r: number, g: number, b: number, alpha: number, key: string, tolerance: number) {
  const c = Number.parseInt(key.slice(1),16);
  return Math.max(Math.abs(r-(c>>16)),Math.abs(g-((c>>8)&255)),Math.abs(b-(c&255))) <= tolerance ? 0 : alpha;
}
export async function prepareGraphic(g: Graphic): Promise<HTMLCanvasElement | null> {
  if (g.kind !== 'image') return null;
  const bytes = pngBytes(g.png!);
  const bitmap = await createImageBitmap(new Blob([bytes],{type:'image/png'}));
  try {
    const canvas = document.createElement('canvas'); canvas.width = bitmap.width; canvas.height = bitmap.height;
    const ctx = canvas.getContext('2d')!;
    ctx.drawImage(bitmap,0,0);
    if (g.keyColor) {
      const data = ctx.getImageData(0,0,canvas.width,canvas.height);
      for (let i=0;i<data.data.length;i+=4)
        data.data[i+3] = keyedAlpha(data.data[i],data.data[i+1],data.data[i+2],data.data[i+3],g.keyColor,g.keyTolerance);
      ctx.putImageData(data,0,0);
    }
    return canvas;
  } finally { bitmap.close(); }
}
export function drawGraphics(ctx: CanvasRenderingContext2D, layers: Graphic[], images: (HTMLCanvasElement | null)[], w: number, h: number) {
  for (const [i,g] of layers.entries()) {
    const x=w*g.x/100,y=h*g.y/100,dx=w*g.width/100,dy=h*g.height/100;
    ctx.save();
    ctx.globalAlpha=g.opacity/255;ctx.fillStyle=g.color;ctx.strokeStyle=g.color;ctx.lineWidth=Math.max(1,w*g.stroke/100);
    ctx.beginPath();
    if (g.kind==='image') { const img=images[i]; if(img) ctx.drawImage(img,x,y,dx,dy); }
    else if (g.kind==='line') {ctx.moveTo(x,y);ctx.lineTo(x+dx,y+dy);ctx.stroke();}
    else {
      if(g.kind==='ellipse')ctx.ellipse(x+dx/2,y+dy/2,dx/2,dy/2,0,0,Math.PI*2);
      else ctx.rect(x,y,dx,dy);
      if(g.stroke===0)ctx.fill();else ctx.stroke();
    }
    ctx.restore();
  }
}
