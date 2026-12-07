import { useEffect, useLayoutEffect, useState, type RefObject } from 'react';

import { drawGraphics, prepareGraphic, type Graphic } from './sstvGraphics';

export type SstvMode = { name: string; width: number; height: number; headerMs?: number; lineMs?: number; lines?: number };
export type Caption = { text: string; x: number; y: number; size: number; color: string; opacity?: number | null };

export function SstvImageCanvas({ canvas, image, mode, layers, graphics, style, onReady, onError }: {
  canvas: RefObject<HTMLCanvasElement | null>; image: File | null; mode: SstvMode | undefined; layers: Caption[]; graphics: Graphic[]; style?: string; onReady: (ready: boolean) => void; onError: (message: string) => void;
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
  const [prepared, setPrepared] = useState<{ layers: Graphic[]; images: (HTMLCanvasElement | null)[] } | null>(null);
  useEffect(() => {
    let cancelled = false;
    void Promise.all(graphics.map(prepareGraphic)).then(images => { if (!cancelled) setPrepared({layers:graphics,images}); })
      .catch(error => { if (!cancelled) onError(String(error)); });
    return () => { cancelled = true; };
  }, [graphics,onError]);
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
      drawPreset(ctx, target.width, target.height, style);
      if (style !== '纯图片' && prepared?.layers === graphics) drawGraphics(ctx, graphics, prepared.images, target.width, target.height);
      for (const layer of style === '纯图片' ? [] : layers) {
        ctx.globalAlpha = (layer.opacity ?? 255) / 255;
        const size = Math.max(2, layer.size * target.width / 100);
        ctx.font = 'bold ' + size + 'px sans-serif'; ctx.fillStyle = layer.color;
        ctx.strokeStyle = '#000000'; ctx.lineWidth = Math.max(1, size / 12);
        ctx.strokeText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
        ctx.fillText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
      }
    ctx.globalAlpha = 1;
    onReady(bitmap !== null && (graphics.length === 0 || prepared?.layers === graphics));
  }, [canvas, image, mode, layers, graphics, style, decoded, prepared, onReady]);
  return <canvas ref={canvas} aria-label="SSTV picture preview" style={{ maxWidth: '100%', height: 'auto' }} />;
}

function drawPreset(ctx: CanvasRenderingContext2D, width: number, height: number, style?: string) {
  if (style === 'QSL 卡片') {
    ctx.fillStyle = 'rgba(16,27,43,0.804)'; ctx.fillRect(0, height * .77, width, height * .23);
    ctx.font = 'bold ' + Math.max(9, width / 38) + 'px sans-serif';
    ctx.fillStyle = '#87cefa'; ctx.fillText('SSTV QSL', width * .035, height * .785);
  } else if (style === '卫星横幅') {
    ctx.fillStyle = 'rgba(9,30,57,0.784)'; ctx.fillRect(0, 0, width, height * .16);
    ctx.font = 'bold ' + Math.max(9, width / 40) + 'px sans-serif';
    ctx.fillStyle = '#ffffff'; ctx.fillText('SATELLITE SSTV', width * .035, height * .035);
  }
}
