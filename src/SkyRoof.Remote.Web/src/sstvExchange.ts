import type { SstvTemplate } from './sstvLibrary';
import { validateGraphics } from './sstvGraphics';

const maxBytes = 24 * 1024 * 1024;
const styles = ['经典呼号', 'QSL 卡片', '卫星横幅', '纯图片'];
type Exchange = {
  schema: number; name: string; template?: SstvTemplate;
  picture?: { name: string; mime: string; data: string };
};
function validateTemplate(template: SstvTemplate) {
  if (!template || typeof template.modeName !== 'string' || !template.modeName ||
      typeof template.call !== 'string' || template.call.length > 60 ||
      typeof template.cw !== 'boolean' || typeof template.fsk !== 'boolean' ||
      (template.style != null && !styles.includes(template.style)) ||
      !Array.isArray(template.layers) || template.layers.length !== 8)
    throw new Error('Invalid SSTV exchange template.');
  validateGraphics(template.graphics);
  for (const [index, item] of template.layers.entries()) {
    if (!item || typeof item.text !== 'string' || item.text.length > (index < 2 ? 60 : 512) ||
        !Number.isFinite(item.x) || item.x < 0 || item.x > 99 ||
        !Number.isFinite(item.y) || item.y < 0 || item.y > 99 ||
        !Number.isFinite(item.size) || item.size < 2 || item.size > 25 ||
        typeof item.color !== 'string' || !/^#[0-9a-f]{6}$/i.test(item.color) ||
        (item.opacity != null && (!Number.isInteger(item.opacity) || item.opacity < 0 || item.opacity > 255)))
      throw new Error('Invalid or non-portable SSTV caption.');
  }
}
function dataUrl(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1]);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
  });
}
export async function createSstvExchangeBlob(name: string, picture: File | null, template?: SstvTemplate) {
  if (template) validateTemplate(template);
  if (!name.trim() || (!template && !picture)) throw new Error('Name and SSTV content required.');
  const draft: Exchange = { schema: 1, name, template };
  if (picture) {
    if (picture.size > 16 * 1024 * 1024) throw new Error('Portable picture exceeds 16 MiB.');
    draft.picture = { name: picture.name, mime: picture.type || 'application/octet-stream', data: await dataUrl(picture) };
  }
  const blob = new Blob([JSON.stringify(draft)], { type: 'application/json' });
  if (blob.size > maxBytes) throw new Error('SSTV exchange exceeds 24 MiB.');
  return blob;
}

export async function exportSstvExchange(name: string, picture: File | null, template: SstvTemplate) {
  const url = URL.createObjectURL(await createSstvExchangeBlob(name, picture, template));
  const link = document.createElement('a');
  link.href = url; link.download = 'skyroof.sstv.json'; link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
export async function importSstvExchange(file: File) {
  if (file.size > maxBytes) throw new Error('SSTV exchange exceeds 24 MiB.');
  const draft = JSON.parse(await file.text()) as Exchange;
  if (!draft || draft.schema !== 1 || typeof draft.name !== 'string' || (!draft.template && !draft.picture))
    throw new Error('Unsupported SSTV exchange.');
  if (draft.template) validateTemplate(draft.template);
  let picture: File | undefined;
  if (draft.picture) {
    const item = draft.picture;
    if (typeof item.name !== 'string' || typeof item.mime !== 'string' || typeof item.data !== 'string')
      throw new Error('Invalid picture record.');
    const bytes = Uint8Array.from(atob(item.data), char => char.charCodeAt(0));
    if (bytes.length > 16 * 1024 * 1024) throw new Error('Portable picture exceeds 16 MiB.');
    picture = new File([bytes], item.name, { type: item.mime });
    const bitmap = await createImageBitmap(picture);
    bitmap.close();
  }
  return { name: draft.name, template: draft.template, picture };
}
