export type StationAutoJob = { jobId: string; mode: string; state: string; running: boolean; lastSequence: number };
export type StationAutoPage = { status: StationAutoJob; events: { sequence: number; state: string; json: string }[] };

export async function autoJobRequest<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch('/api/v1/station/auto-jobs' + path, {
    ...init, credentials: 'include', cache: 'no-store'
  });
  if (!response.ok) throw new Error(await response.text() || 'Station job HTTP ' + response.status);
  return response.json() as Promise<T>;
}
