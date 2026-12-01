import { useEffect, useRef, type RefObject } from 'react';

export type SstvMode = { name: string; width: number; height: number };
export type Caption = { text: string; x: number; y: number; size: number; color: string };

export function SstvImageCanvas({ canvas, image, mode, layers }: {
  canvas: RefObject<HTMLCanvasElement | null>; image: File | null; mode: SstvMode | undefined; layers: Caption[];
}) {
  const bitmap = useRef<ImageBitmap | null>(null);
  useEffect(() => {
    let cancelled = false;
    bitmap.current?.close(); bitmap.current = null;
    if (!image) return;
    void createImageBitmap(image).then(decoded => {
      if (cancelled) { decoded.close(); return; }
      bitmap.current = decoded;
      render();
    }).catch(() => { if (!cancelled) render(); });
    function render() {
      const target = canvas.current;
      if (target) target.dispatchEvent(new Event('sstv-image-ready'));
    }
    return () => { cancelled = true; bitmap.current?.close(); bitmap.current = null; };
  }, [canvas, image]);
  useEffect(() => {
    const target = canvas.current;
    if (!target || !mode) return;
    function draw() {
      if (!target || !mode) return;
      target.width = mode.width; target.height = mode.height;
      const ctx = target.getContext('2d');
      if (!ctx) return;
      ctx.fillStyle = '#ffffff'; ctx.fillRect(0, 0, target.width, target.height);
      if (bitmap.current) ctx.drawImage(bitmap.current, 0, 0, target.width, target.height);
      ctx.textBaseline = 'top';
      for (const layer of layers) {
        const size = Math.max(2, layer.size * target.width / 100);
        ctx.font = 'bold ' + size + 'px sans-serif'; ctx.fillStyle = layer.color;
        ctx.strokeStyle = '#000000'; ctx.lineWidth = Math.max(1, size / 12);
        ctx.strokeText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
        ctx.fillText(layer.text, layer.x * target.width / 100, layer.y * target.height / 100);
      }
    }
    draw();
    target.addEventListener('sstv-image-ready', draw);
    return () => target.removeEventListener('sstv-image-ready', draw);
  }, [canvas, image, mode, layers]);
  return <canvas ref={canvas} aria-label="SSTV picture preview" style={{ maxWidth: '100%', height: 'auto' }} />;
}
