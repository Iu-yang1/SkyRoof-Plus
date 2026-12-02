import { useSyncExternalStore } from 'react';
import catalog from './ui-catalog.json';

export type UiLanguage = 'en' | 'zh-CN';
const preference = 'skyroof.ui.language';
const listeners = new Set<() => void>();
const chinese: Readonly<Record<string, string>> = catalog.zh;
const english: Readonly<Record<string, string>> = catalog.en;
function storedLanguage(): UiLanguage {
  try { return localStorage.getItem(preference) === 'zh-CN' ? 'zh-CN' : 'en'; }
  catch (error) { console.warn('Unable to read UI language preference', error); return 'en'; }
}
let language = storedLanguage();
document.documentElement.lang = language;
function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}
export function useUiLanguage() {
  return useSyncExternalStore(subscribe, () => language, () => 'en');
}
export function setUiLanguage(next: UiLanguage) {
  if (next === language) return;
  language = next;
  document.documentElement.lang = next;
  try { localStorage.setItem(preference, next); }
  catch (error) { console.warn('Unable to save UI language preference', error); }
  listeners.forEach(listener => listener());
}
export function uiText(source: string): string {
  const dictionary = language === 'zh-CN' ? chinese : english;
  return Object.prototype.hasOwnProperty.call(dictionary, source) ? dictionary[source] : source;
}
