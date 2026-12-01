import { useEffect, useLayoutEffect, useState, type RefObject } from 'react';

export type SstvMode = { name: string; width: number; height: number };
export type Caption = { text: string; x: number; y: number; size: number; color: string };

export function SstvImageCanvas({ canvas, image, mode, layers, onReady, onError }: {
  canvas: RefObject<HTMLCanvasElement | null>; image: File | null; mode: SstvMode | undefined; layers: Caption[]; onReady: (ready: boolean) => void; onError: (message: string) => void;
}) {
  const [decoded, setDecoded] = useState<{ file: File; bitmap: ImageBitmap } | null>(null);
  useEffect(() => {
    let cancelled = false;
    let bitmap: ImageBitmap | null = null;
    setDecoded(null);
    if (image) void createImageBitmap(image).then(result => {
      if (cancelled) { result.close(); return; }
      bitmap = result;
      setDecoded({ file: image, bitmap: result });
    }).catch(() => { if (!cancelled) onError('Unable to decode source picture.'); });
    return () => { cancelled = true; bitmap?.close(); };
  }, [image, onError]);
  useLayoutEffect(() => {
    const target = canvas.current;
    if (!target || !mode) { onReady(false); return; }
    const bitmap = decoded && decoded.file === image ? decoded.bitmap : null;
      target.width = mode.width; target.height = mode.height;
      const ctx = target.getContext('2d');
      if (!ctx) { onReady(false); return; }
      ctx.fillStyle = '#ffffff'; ctx.fillRect(0, 0, target.width, target.height);
      if (bitmap) ctx.drawImage(bitmap, 0, 0, target.width, target.height);
      ctx.textBaseline = 'top';
      for (const layer of layers) {
        const size = Math.max(2, layer.size * target.width / 100);
        ctx.font = 'bold ' + size + 'px sans-serif'; ctx.fillStyle = layer.color;
        ctx.strokeStyle = '#000000'; ctx.lineWidth = Math.max(1, size / 12);
        ctx.strokeText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
        ctx.fillText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
      }
    onReady(bitmap !== null);
  }, [canvas, image, mode, layers, decoded, onReady]);
  return <canvas ref={canvas} aria-label="SSTV picture preview" style={{ maxWidth: '100%', height: 'auto' }} />;
}
