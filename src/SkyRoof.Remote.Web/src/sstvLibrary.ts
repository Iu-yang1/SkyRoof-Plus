import type { Caption } from './SstvImageCanvas';
import type { Graphic } from './sstvGraphics';

export type SstvTemplate = {
  modeName: string; layers: Caption[]; call: string; cw: boolean; fsk: boolean; style?: string; graphics?: Graphic[] | null;
};
type LibraryValue = { kind: 'picture'; name: string; file: File } |
  { kind: 'template'; name: string; template: SstvTemplate };
export type LibraryEntry = LibraryValue & { id: number };

function openLibrary(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('skyroof-sstv-library', 1);
    request.onupgradeneeded = () => request.result.createObjectStore('entries', {
      keyPath: 'id', autoIncrement: true
    });
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}

async function transact<T>(mode: IDBTransactionMode, action: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await openLibrary();
  try {
    return await new Promise<T>((resolve, reject) => {
      const transaction = db.transaction('entries', mode);
      const request = action(transaction.objectStore('entries'));
      transaction.oncomplete = () => resolve(request.result);
      transaction.onabort = () => reject(transaction.error ?? request.error ?? new Error('Library transaction aborted'));
    });
  } finally { db.close(); }
}

export function listSstvLibrary(): Promise<LibraryEntry[]> {
  return transact('readonly', store => store.getAll());
}

export function saveSstvLibrary(entry: LibraryValue): Promise<IDBValidKey> {
  return transact('readwrite', store => store.add(entry));
}

export function deleteSstvLibrary(id: number): Promise<undefined> {
  return transact('readwrite', store => store.delete(id));
}
