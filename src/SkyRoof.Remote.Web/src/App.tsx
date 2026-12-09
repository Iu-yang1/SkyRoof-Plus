import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { DockviewReact, type DockviewApi, type DockviewReadyEvent } from 'dockview-react';
import { connectControl, queryStation, signIn, DeviceHubContext, WorkspaceActiveContext, StationIdentityContext, type StationInfo } from './host';
import { UiLanguagePicker } from './UiLanguagePicker';
import { uiText, uiStatus, useUiLanguage } from './ui-language';
import { type HubConnection } from '@microsoft/signalr';
import { RadioPanel } from './RadioPanel';
import { AudioPanel } from './AudioPanel';
import { TrackingPanel } from './TrackingPanel';
import { RotatorPanel } from './RotatorPanel';
import { SpectrumPanel } from './SpectrumPanel';
import { RfScopePanel } from './RfScopePanel';

import { StationWorkspaceTabs, StationFrame, useStationWorkspaces, useEmbeddedWorkspace } from './StationWorkspaces';
import { CameraPanel } from './CameraPanel';
import { TelemetryPanel } from './TelemetryPanel';
import { OfflineTelemetryPanel } from './OfflineTelemetryPanel';
import { DigitalPanel } from './DigitalPanel';
import { StationDataPanel } from './StationDataPanel';
import { RecorderPanel } from './RecorderPanel';
import { SstvPanel } from './SstvPanel';
import { AfcPanel } from './AfcPanel';
import { AccessTokensPanel } from './AccessTokensPanel';
import { HardwareConfigurationPanel } from './HardwareConfigurationPanel';
function RfSpectrumPanel() { return <RfScopePanel />; }
function AfSpectrumPanel() { return <SpectrumPanel audioFrequency />; }
const components = {
  radio: RadioPanel, audio: AudioPanel, scope: RfSpectrumPanel, afscope: AfSpectrumPanel,
  satellites: TrackingPanel, rotator: RotatorPanel, digital: DigitalPanel, telemetry: TelemetryPanel, offlineTelemetry: OfflineTelemetryPanel, camera: CameraPanel, stationdata: StationDataPanel, recorder: RecorderPanel, afc: AfcPanel, hardware: HardwareConfigurationPanel, sstv: SstvPanel
};

const workspacePanels = [
  { id: 'radio', title: 'Radio', component: 'radio' },
  { id: 'scope', title: 'Spectrum', component: 'scope' },
  { id: 'af-scope', title: 'AF Spectrum', component: 'afscope' },
  { id: 'sat', title: 'Satellites', component: 'satellites' },
  { id: 'rot', title: 'Rotator', component: 'rotator' },
  { id: 'audio', title: 'RX Audio', component: 'audio' },
  { id: 'digital', title: 'Digital', component: 'digital' },
  { id: 'telemetry', title: 'Telemetry', component: 'telemetry' },
  { id: 'offline-telemetry', title: 'Offline Telemetry', component: 'offlineTelemetry' },
  { id: 'camera', title: 'Camera', component: 'camera' },
  { id: 'stationdata', title: 'Station Data', component: 'stationdata' },
  { id: 'recorder', title: 'Recorder', component: 'recorder' },
  { id: 'afc', title: 'AFC', component: 'afc' },
  { id: 'hardware', title: 'Hardware Settings', component: 'hardware' },
  { id: 'sstv', title: 'SSTV', component: 'sstv' }
];

function Workbench({ station }: { station: string }) {
  const api = useRef<DockviewApi | null>(null);
  const language = useUiLanguage();
  const updateTitles = useCallback((dock: DockviewApi) => {
    for (const panel of workspacePanels) dock.getPanel(panel.id)?.api.setTitle(uiText(panel.title));
  }, []);
  useEffect(() => { if (api.current) updateTitles(api.current); }, [language, updateTitles]);
  const key = 'skyroof.layout.' + station;
  const onReady = useCallback((ready: DockviewReadyEvent) => {
    api.current = ready.api;
    const saved = localStorage.getItem(key);
    if (saved) {
      try { ready.api.fromJSON(JSON.parse(saved)); updateTitles(ready.api); return; }
      catch { localStorage.removeItem(key); }
    }
    ready.api.addPanel({ id: 'radio', title: 'Radio', component: 'radio' });
    ready.api.addPanel({ id: 'scope', title: 'Spectrum', component: 'scope',
      position: { referencePanel: 'radio', direction: 'below' } });
    ready.api.addPanel({ id: 'af-scope', title: 'AF Spectrum', component: 'afscope',
      position: { referencePanel: 'scope', direction: 'below' } });
    ready.api.addPanel({ id: 'sat', title: 'Satellites', component: 'satellites',
      position: { referencePanel: 'radio', direction: 'right' } });
    ready.api.addPanel({ id: 'rot', title: 'Rotator', component: 'rotator',
      position: { referencePanel: 'sat', direction: 'below' } });
    ready.api.addPanel({ id: 'audio', title: 'RX Audio', component: 'audio',
      position: { referencePanel: 'rot', direction: 'below' } });
    ready.api.addPanel({ id: 'digital', title: 'Digital', component: 'digital',
      position: { referencePanel: 'scope', direction: 'right' } });
    updateTitles(ready.api);
  }, [key, updateTitles]);

  return <div className="workspace">
    <div className="toolbar"><span>WORKSPACE · {station}</span>
      <label>VIEW <select aria-label="Open workspace panel" value="" onChange={e => {
        const item = workspacePanels.find(p => p.id === e.target.value);
        const dock = api.current;
        if (item && dock) {
          const existing = dock.getPanel(item.id);
          if (dock.hasMaximizedGroup()) dock.exitMaximizedGroup();
          const panel = existing ?? dock.addPanel({ ...item, title: uiText(item.title) });
          panel.api.setActive();
          if (item.id === 'offline-telemetry') panel.api.maximize();
        }
      }}>
        <option value="">Open panel…</option>
        {workspacePanels.map(item => <option key={item.id} value={item.id}>{uiText(item.title)}</option>)}
      </select></label>
      <button onClick={() => {
        const dock=api.current;
        if(!dock)return;
        const panel=dock.getPanel('offline-telemetry')??dock.addPanel({id:'offline-telemetry',title:uiText('Offline Telemetry'),component:'offlineTelemetry'});
        panel.api.setActive();panel.api.maximize();
      }}>OFFLINE TELEMETRY</button>
      <button onClick={()=>api.current?.exitMaximizedGroup()}>RESTORE LAYOUT</button>
      <button onClick={() => {
        if (api.current) localStorage.setItem(key, JSON.stringify(api.current.toJSON()));
      }}>SAVE LAYOUT</button>
      <button onClick={() => { if (api.current && !api.current.getPanel('telemetry')) api.current.addPanel({ id: 'telemetry', title: uiText('Telemetry'), component: 'telemetry' }); }}>TELEMETRY</button>
      <button onClick={() => { if (api.current && !api.current.getPanel('camera')) api.current.addPanel({ id: 'camera', title: uiText('Camera'), component: 'camera' }); }}>CAMERA</button>
      <button onClick={() => { if (api.current && !api.current.getPanel('stationdata')) api.current.addPanel({ id: 'stationdata', title: uiText('Station Data'), component: 'stationdata' }); }}>STATION DATA</button>
      <button onClick={() => { if (api.current && !api.current.getPanel('recorder')) api.current.addPanel({ id: 'recorder', title: uiText('Recorder'), component: 'recorder' }); }}>RECORDER</button>
      <button onClick={() => { if (api.current && !api.current.getPanel('afc')) api.current.addPanel({ id: 'afc', title: uiText('AFC'), component: 'afc' }); }}>AFC</button>
    </div>
    <div className="dock">
      <DockviewReact className="dockview-theme-abyss" onReady={onReady} components={components} />
    </div>
  </div>;
}

export default function App() {
  const [station, setStation] = useState<StationInfo | null>(null);
  const [loading, setLoading] = useState(true);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [status, setStatus] = useState('Disconnected');
  const [error, setError] = useState('');
  const workspaces = useStationWorkspaces();
  const embedded = useEmbeddedWorkspace();
  const localActive = workspaces.active === 'local' && embedded.active;
  const [hub, setHub] = useState<HubConnection | null>(null);

  useEffect(() => {
    void queryStation().then(setStation).catch(err => setError(String(err)))
      .finally(() => setLoading(false));
  }, []);
  useEffect(() => {
    if (!station) return;
    let closed = false;
    let connection: HubConnection | null = null;
    let retryTimer: number | null = null;

    const reconnect = async () => {
      if (closed) return;
      try {
        const next = await connectControl();
        if (closed) { await next.stop(); return; }
        connection = next;
        next.onreconnecting(() => {
          if (!closed) setStatus('SignalR reconnecting');
        });
        next.onreconnected(() => {
          if (!closed) setStatus('SignalR/MessagePack connected');
        });
        next.onclose(() => {
          if (closed || connection !== next) return;
          connection = null;
          setHub(null);
          setStatus('SignalR disconnected · retrying');
          retryTimer = window.setTimeout(() => { void reconnect(); }, 3000);
        });
        setHub(next);
        setStatus('SignalR/MessagePack connected');
      } catch (err) {
        if (closed) return;
        setStatus('SignalR unavailable · retrying: ' + String(err));
        retryTimer = window.setTimeout(() => { void reconnect(); }, 3000);
      }
    };

    void reconnect();
    return () => {
      closed = true;
      if (retryTimer !== null) window.clearTimeout(retryTimer);
      if (connection) void connection.stop();
      setHub(null);
    };
  }, [station]);
  const submit = async (ev: FormEvent<HTMLFormElement>) => {
    ev.preventDefault();
    setError('');
    try {
      await signIn(username, password);
      setStation(await queryStation());
    } catch (err) { setError(String(err)); }
    setPassword('');
  };

  if (loading) return <main className="login">Connecting...</main>;
  if (!station) return <main className="login"><form onSubmit={ev => void submit(ev)}>
    <h1>SkyRoof Remote</h1><p>Station Login</p><UiLanguagePicker />
    <label>USER<input autoComplete="username" value={username} onChange={ev => setUsername(ev.target.value)} /></label>
    <label>PASSWORD<input autoComplete="current-password" type="password" value={password} onChange={ev => setPassword(ev.target.value)} /></label>
    {error && <p className="error" role="alert">{error}</p>}
    <button type="submit">SIGN IN</button>
  </form></main>;

  return <div className="app">
    <div className="titlebar"><strong>SkyRoof</strong><span>REMOTE V1 · DEV PROTOTYPE</span>
      <small>{station.stationId || 'default'} · {station.user} · {uiStatus(status)}</small><UiLanguagePicker /><AccessTokensPanel /></div>
    {!embedded.embedded && <StationWorkspaceTabs workspaces={workspaces} />}
    <div className="workspace-slot" style={{ display: workspaces.active === 'local' ? 'flex' : 'none' }}>
      <DeviceHubContext.Provider value={hub}>
        <WorkspaceActiveContext.Provider value={localActive}>
          <StationIdentityContext.Provider value={station}><Workbench station="local" /></StationIdentityContext.Provider>
        </WorkspaceActiveContext.Provider>
      </DeviceHubContext.Provider>
    </div>
    {!embedded.embedded && workspaces.origins.map(origin =>
      <StationFrame key={origin} origin={origin} active={workspaces.active === origin} />)}
    <footer className="status">{station.runtimeMode} · Device CAT via Station Core · AF/RF DSP · Native CAT/PCM · Development</footer>
  </div>;
}
