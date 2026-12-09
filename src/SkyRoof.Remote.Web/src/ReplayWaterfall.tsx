import { useEffect, useRef, useMemo, type MouseEvent } from 'react';
import type { ReplaySpectrum, ReplayKnot } from './offlineReplayApi';

export function ReplayWaterfall({ spectrum, offset, bandwidth = 0, track, conjugate = false, samplePosition, playback = false, onTune }: {
  spectrum: ReplaySpectrum; offset: number; bandwidth?: number; track: ReplayKnot[];
  conjugate?: boolean; samplePosition?: number; playback?: boolean; onTune: (hz: number) => void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const peakCanvas = useRef<HTMLCanvasElement>(null);
  const rows = spectrum.rows;
  const width = spectrum.fftSize;
  const sign = conjugate ? -1 : 1;
  const xAt = (hz: number) => width * (.5 + sign * hz / spectrum.sampleRate);
  const raster = useMemo(() => {
    if (!rows?.length) return undefined;
    const image = new ImageData(width, rows.length);
    rows.forEach((row, y) => row.dbfs.forEach((db, x) => {
      if (x >= width) return;
      const v = Math.max(0, Math.min(1, (db + 110) / 100));
      const at = 4 * (y * width + x);
      image.data[at] = Math.round(255 * Math.max(0, (v - .55) / .45));
      image.data[at + 1] = Math.round(255 * Math.max(0, (v - .25) / .75));
      image.data[at + 2] = Math.round(255 * Math.min(1, v * 2));
      image.data[at + 3] = 255;
    }));
    return image;
  }, [rows, width]);
  useEffect(() => {
    if (!rows?.length || !raster) return;
    const context = canvas.current?.getContext('2d');
    if (!context) return;
    const height = rows.length;
    context.putImageData(raster, 0, 0);
    if (bandwidth > 0) {
      context.fillStyle = '#ffce5429';
      const bw = bandwidth / spectrum.sampleRate * width;
      context.fillRect(xAt(offset)-bw/2,0,bw,height);
    }
    context.strokeStyle = '#ffce54'; context.lineWidth = Math.max(1,width/800);
    context.beginPath();
    const first = Number(rows[0].firstSample ?? 0), last = Number(rows[height - 1].endSample);
    if (track.length > 0) {
      const sorted = [...track].sort((a,b)=>a.sampleIndex-b.sampleIndex);
      const interpolate = (sample: number) => {
        const i=sorted.findIndex(p=>p.sampleIndex>=sample);
        if(i===0)return sorted[0].offsetHz;
        if(i<0)return sorted[sorted.length-1].offsetHz;
        const a=sorted[i-1],b=sorted[i];
        return a.offsetHz+(b.offsetHz-a.offsetHz)*(sample-a.sampleIndex)/Math.max(1,b.sampleIndex-a.sampleIndex);
      };
      context.moveTo(xAt(offset+interpolate(first)),0);
      sorted.filter(p=>p.sampleIndex>first&&p.sampleIndex<last).forEach(p=>context.lineTo(xAt(offset+p.offsetHz),(p.sampleIndex-first)/Math.max(1,last-first)*height));
      context.lineTo(xAt(offset+interpolate(last)),height);
    } else { context.moveTo(xAt(offset),0); context.lineTo(xAt(offset),height); }
    context.stroke();
    if (samplePosition !== undefined && samplePosition>=first && samplePosition<=last && last>first) {
      const y=(samplePosition-first)/(last-first)*height;
      context.strokeStyle='#ffffff'; context.beginPath(); context.moveTo(0,y);context.lineTo(width,y);context.stroke();
    }
  }, [raster, rows, offset, bandwidth, track, conjugate, samplePosition, spectrum.sampleRate, width]);
  useEffect(() => {
    const context=peakCanvas.current?.getContext('2d');
    if(!context||!rows?.length)return;
    const height=160;
    context.fillStyle='#0c1422';context.fillRect(0,0,width,height);
    context.strokeStyle='#284258';context.lineWidth=1;
    for(let i=1;i<8;i++){context.beginPath();context.moveTo(i*width/8,0);context.lineTo(i*width/8,height);context.stroke();}
    for(let i=1;i<5;i++){context.beginPath();context.moveTo(0,i*height/5);context.lineTo(width,i*height/5);context.stroke();}
    const peak=new Float32Array(width);peak.fill(-180);
    for(const row of playback ? rows.slice(-1) : rows)row.dbfs.forEach((db,x)=>{if(x<width)peak[x]=Math.max(peak[x],db);});
    context.strokeStyle='#53d9e8';context.beginPath();
    peak.forEach((db,x)=>{const y=(1-Math.max(0,Math.min(1,(db+110)/100)))*(height-1);if(x===0)context.moveTo(x,y);else context.lineTo(x,y);});
    context.stroke();
    const x=xAt(offset);
    if(bandwidth>0){const bw=bandwidth/spectrum.sampleRate*width;context.fillStyle='#ffce5429';context.fillRect(x-bw/2,0,bw,height);}
    context.strokeStyle='#ffce54';context.beginPath();context.moveTo(x,0);context.lineTo(x,height);context.stroke();
  },[rows,width,spectrum.sampleRate,offset,bandwidth,conjugate,playback]);
  if (!rows?.length) return null;
  const tune = (event: MouseEvent<HTMLCanvasElement>) => {
    const bounds=event.currentTarget.getBoundingClientRect();
    onTune(Math.round(sign*((event.clientX-bounds.left)/bounds.width-.5)*spectrum.sampleRate));
  };
  return <div className="replay-plots">
    <canvas ref={peakCanvas} width={width} height={160} aria-label={playback ? "Playback spectrum" : "Recording peak spectrum"} onClick={tune}/>
    <canvas ref={canvas} width={width} height={rows.length} aria-label="Recording waterfall" onClick={tune}/>
    <div className="replay-axis"><span>−{spectrum.sampleRate/2} Hz</span><span>0 Hz · dBFS −110…−10</span><span>+{spectrum.sampleRate/2} Hz</span></div>
    <small>{(Number(rows[0].firstSample??0)/spectrum.sampleRate).toFixed(1)}–{(Number(rows[rows.length-1].endSample)/spectrum.sampleRate).toFixed(1)} s · {playback ? "Playback spectrum / rolling waterfall" : "Peak spectrum / overview"}</small>
  </div>;
}
