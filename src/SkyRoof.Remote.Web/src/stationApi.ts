export async function stationApi<T>(path: string, body?: unknown): Promise<T> {
  const response = await fetch('/api/v1/station/' + path, {
    credentials: 'include', cache: 'no-store',
    ...(body === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
  });
  if (!response.ok) throw new Error('Station API HTTP ' + response.status);
  return await response.json() as T;
}
