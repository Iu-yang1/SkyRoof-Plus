import { useState } from 'react';
import type { Entry, PlannedPasses } from './PassSchedulePanel';
import { stationApi } from './stationApi';

type Target = { id: string; label: string; tracking: object; priority: number; recordAudio: boolean; recordIq?: boolean; minimumPeakDegrees: number };
type Group = { id: string; name: string; targets?: Target[] };
type Groups = { revision?: string; groups?: Group[] };
type Props = { available: boolean; planned: PlannedPasses | null; priority: number; record: boolean; recordIq: boolean; onPlan: (passes: Entry[]) => void };
const id = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2, '0')).join('');
const blank = (): Group => ({ id: id(), name: '', targets: [] });

export function TargetGroupsPanel({ available, planned, priority, record, recordIq, onPlan }: Props) {
  const [state, setState] = useState<Groups>({});
  const [draft, setDraft] = useState<Group>(blank);
  const [draftRevision, setDraftRevision] = useState("0");
  const [peak, setPeak] = useState(0);
  const [hours, setHours] = useState(24);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function run(action: () => Promise<void>) {
    setBusy(true); setError('');
    try { await action(); } catch (e) { setError(String(e)); } finally { setBusy(false); }
  }
  async function save(remove: boolean) {
    const reply = await stationApi<Groups>('groups/save', { expectedRevision: draftRevision, group: draft, delete: remove });
    setState(reply); setDraftRevision(reply.revision ?? '0');
    if (remove) setDraft(blank());
  }
  async function plan() {
    await save(false);
    const start = Date.now();
    const result = await stationApi<{ passes?: Entry[] }>('groups/plan', {
      groupId: draft.id, startUtcMilliseconds: String(start), endUtcMilliseconds: String(start + hours * 3600000), finishCurrent: true
    });
    onPlan(result.passes ?? []);
  }
  return <details><summary>STATION SATELLITE GROUPS</summary>
    <button disabled={!available || busy} onClick={() => void run(async () => {
      const reply = await stationApi<Groups>('groups'); setState(reply);
      if (!draft.name && !draft.targets?.length) setDraftRevision(reply.revision ?? '0');
    })}>REFRESH GROUPS</button>
    <select aria-label="Saved groups" value={state.groups?.some(g => g.id === draft.id) ? draft.id : ''} onChange={e => {
      const group = state.groups?.find(g => g.id === e.target.value);
      setDraft(group ? { ...group, targets: [...(group.targets ?? [])] } : blank());
      setDraftRevision(state.revision ?? '0');
    }}><option value="">New group</option>{state.groups?.map(g => <option key={g.id} value={g.id}>{g.name}</option>)}</select>
    <label>Group name <input value={draft.name} onChange={e => setDraft({ ...draft, name: e.target.value })}/></label>
    <label>Minimum peak ° <input type="number" min="0" max="90" value={peak} onChange={e => setPeak(Number(e.target.value))}/></label>
    <button disabled={!planned || busy} onClick={() => {
      if (planned) setDraft({ ...draft, targets: [...(draft.targets ?? []), { id: id(), label: planned.label,
        tracking: planned.tracking, priority, recordAudio: record, recordIq, minimumPeakDegrees: peak }] });
    }}>ADD LAST PLANNED TARGET</button>
    {draft.targets?.map(t => <p key={t.id}>{t.label} · priority {t.priority ?? 0} · peak {t.minimumPeakDegrees ?? 0}° · {t.recordIq ? 'IQ' : t.recordAudio ? 'AF' : 'Off'}
      <button onClick={() => setDraft({ ...draft, targets: draft.targets?.filter(x => x.id !== t.id) })}>REMOVE TARGET</button></p>)}
    <button disabled={!available || busy || !draft.name.trim()} onClick={() => void run(() => save(false))}>SAVE GROUP</button>
    <button disabled={!available || busy || !state.groups?.some(g => g.id === draft.id)} onClick={() => void run(() => save(true))}>DELETE GROUP</button>
    <label>Planning hours <input type="number" min="1" max="72" value={hours} onChange={e => setHours(Number(e.target.value))}/></label>
    <button disabled={!available || busy || !draft.name.trim() || !draft.targets?.length} onClick={() => void run(plan)}>PLAN GROUP AND QUEUE</button>
    {error && <p role="alert">{error}</p>}
    <small>Group planning uses saved target tracking parameters and Station UTC orbit calculations. Review the draft before starting.</small>
  </details>;
}
