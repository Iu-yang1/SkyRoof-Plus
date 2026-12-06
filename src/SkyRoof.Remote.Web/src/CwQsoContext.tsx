import { createContext, useContext, useState, type ReactNode } from 'react';

import { type CwFields, type CwStep } from './cw-qso-workflow';
export { cwSteps, validCall, validateCwText, expandCwTemplate, prepareCwStep, nextCwStep } from './cw-qso-workflow';
export type { CwFields, CwStep } from './cw-qso-workflow';

type Event = { id: number; utc: string; kind: string; text: string };
type Workspace = {
  fields: CwFields; setField: (name: keyof CwFields, value: string) => void;
  step: CwStep; setStep: (value: CwStep) => void; reset: () => void;
  events: Event[]; add: (kind: string, text: string) => void;
  generation: number;
};
const Context = createContext<Workspace | null>(null);
const empty = (myCall = ''): CwFields => ({ call: '', myCall, sent: '599', received: '' });
export function CwQsoProvider({ children }: { children: ReactNode }) {
  const [fields, setFields] = useState<CwFields>(() => empty());
  const [step, setStep] = useState<CwStep>('Call');
  const [events, setEvents] = useState<Event[]>([]);
  const [generation, setGeneration] = useState(0);
  const value: Workspace = { fields, step, setStep, events, generation,
    setField: (name, text) => setFields(old => ({ ...old, [name]: text.toUpperCase() })),
    reset: () => { setFields(old => empty(old.myCall)); setStep('Call'); setGeneration(g => g + 1); },
    add: (kind, text) => setEvents(old => [...old.slice(-199),
      { id: (old.at(-1)?.id ?? 0) + 1, utc: new Date().toISOString(), kind, text }])
  };
  return <Context.Provider value={value}>{children}</Context.Provider>;
}
export function useCwQso() {
  const value = useContext(Context);
  if (!value) throw new Error('CW workspace context is missing.');
  return value;
}
