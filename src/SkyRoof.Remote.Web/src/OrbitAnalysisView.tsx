export type SkyPoint = { azimuthDegrees?: number; elevationDegrees?: number; utcMilliseconds: string; orbitBackend?: string; dataQuality?: string };
export type PassWindow = { aosUtcMilliseconds: string; losUtcMilliseconds: string; culminationUtcMilliseconds: string; maximumElevationDegrees?: number; actualAos?: boolean; actualLos?: boolean; skyPath?: SkyPoint[] };
export type PassResult = { passes?: PassWindow[]; commonMoonVisibility?: boolean };
type GroundPoint = { latitudeDegrees?: number; longitudeDegrees?: number; utcMilliseconds: string; orbitBackend?: string; dataQuality?: string };
export type GroundResult = { points?: GroundPoint[]; siteLatitudeDegrees?: number; siteLongitudeDegrees?: number };

const utc = (ms: string) => new Date(Number(ms)).toISOString().replace('T', ' ').slice(0, 19);
function skyPath(points: SkyPoint[]) {
  return points.map(p => {
    const a = (p.azimuthDegrees ?? 0) * Math.PI / 180;
    const r = (90 - (p.elevationDegrees ?? 0)) / 90 * 90;
    return (100 + r * Math.sin(a)) + ',' + (100 - r * Math.cos(a));
  }).join(' ');
}
function groundPath(points: GroundPoint[]) {
  let previous: number | undefined;
  return points.map(p => {
    const lon = p.longitudeDegrees ?? 0;
    const move = previous === undefined || Math.abs(lon - previous) > 180;
    previous = lon;
    return (move ? 'M' : 'L') + (lon + 180) + ' ' + (90 - (p.latitudeDegrees ?? 0));
  }).join(' ');
}

export function OrbitAnalysisView({ passes, ground }: { passes: PassResult | null; ground: GroundResult | null }) {
  return <>
    {passes && <section>
      <h4>{passes.commonMoonVisibility ? 'COMMON MOON WINDOWS' : 'PREDICTED PASSES'} · UTC</h4>
      {(passes.passes ?? []).length === 0 && <p>No visible passes in the requested window.</p>}
      {(passes.passes ?? []).map(p => <details key={p.aosUtcMilliseconds}>
        <summary>{utc(p.aosUtcMilliseconds)} – {utc(p.losUtcMilliseconds)} · peak {(p.maximumElevationDegrees ?? 0).toFixed(1)}°</summary>
        <p>Peak {utc(p.culminationUtcMilliseconds)} · {p.actualAos ? 'AOS' : 'window start'} / {p.actualLos ? 'LOS' : 'window end'}</p>
        <svg viewBox="0 0 200 200" width="100%" style={{ maxWidth: 260 }} aria-label="Station predicted sky path">
          {[30, 60, 90].map(r => <circle key={r} cx="100" cy="100" r={r} fill="none" stroke="currentColor" opacity=".35"/>)}
          <path d="M10 100H190 M100 10V190" stroke="currentColor" opacity=".35"/>
          <polyline points={skyPath(p.skyPath ?? [])} fill="none" stroke="#66d9ef" strokeWidth="2"/>
          <text x="100" y="9" textAnchor="middle" fill="currentColor" fontSize="10">N</text>
          <text x="194" y="103" textAnchor="middle" fill="currentColor" fontSize="10">E</text>
          <text x="100" y="199" textAnchor="middle" fill="currentColor" fontSize="10">S</text>
          <text x="5" y="103" textAnchor="middle" fill="currentColor" fontSize="10">W</text>
        </svg>
        <small>{p.skyPath?.[0]?.orbitBackend} · {p.skyPath?.[0]?.dataQuality}</small>
      </details>)}
    </section>}
    {ground && <section>
      <h4>GROUND TRACK · longitude / latitude</h4>
      <svg viewBox="0 0 360 180" width="100%" aria-label="Station ground track on coordinate grid">
        <rect width="360" height="180" fill="none" stroke="currentColor" opacity=".4"/>
        {[60,120,180,240,300].map(x => <path key={x} d={'M'+x+' 0V180'} stroke="currentColor" opacity=".2"/>)}
        {[30,60,90,120,150].map(y => <path key={y} d={'M0 '+y+'H360'} stroke="currentColor" opacity=".2"/>)}
        <path d={groundPath(ground.points ?? [])} fill="none" stroke="#66d9ef" strokeWidth="1.5"/>
        <circle cx={(ground.siteLongitudeDegrees ?? 0)+180} cy={90-(ground.siteLatitudeDegrees ?? 0)} r="3" fill="#ffd166"/>
      </svg>
      <small>{ground.points?.length ?? 0} points · {ground.points?.[0]?.orbitBackend} · {ground.points?.[0]?.dataQuality}</small>
    </section>}
  </>;
}
