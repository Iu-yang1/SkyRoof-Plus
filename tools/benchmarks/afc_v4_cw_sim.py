"""Independent reproduction of pre-GNN V4 CW detector, not C# integration test.
Requires numpy and scipy. Run with --baseline for the original confidence gate."""
import argparse
import json
import numpy as np
from scipy.signal import firwin,lfilter
FS=24000
SIZES=(1024,2048,4096,8192,16384)
SEED=20261204
rng=np.random.default_rng(SEED)
win={n:np.hanning(n) for n in SIZES}
BASELINE=False

def candidate(x,expected):
    n=len(x); m=n*4; bin_hz=FS/m
    w=x*win[n]; p=np.abs(np.fft.fft(w,m))**2
    lo=int(np.ceil((expected-55)/bin_hz)); hi=int(np.floor((expected+55)/bin_hz)); b=np.arange(lo,hi+1)
    peaks=b[(p[b%m]>=p[(b-1)%m])&(p[b%m]>=p[(b+1)%m])]
    if not len(peaks): return None
    k=peaks[np.argmax(p[peaks%m])]; peak=p[k%m]
    usable=min(m//2-1,int(8000/bin_hz)); mx=p[np.arange(-usable,usable+1)%m].max()
    if peak<=1e-18 or peak<mx*.0001: return None
    d=12+4*np.arange(48); noise=max(1e-18,np.median(np.r_[p[(k-d)%m],p[(k+d)%m]])/np.log(2)); ratio=peak/noise
    confidence=np.clip((10*np.log10(ratio)-(5 if BASELINE else 3))/(18 if BASELINE else 14),0,1)
    if ratio<(16 if BASELINE else 14) or confidence<.6 or np.any((abs(peaks-k)>8)&(p[peaks%m]>.4*peak)): return None
    t=np.arange(n)/FS
    def power(f): return abs(np.sum(w*np.exp(-2j*np.pi*f*t)))**2
    left=(k-1)*bin_hz; right=(k+1)*bin_hz; g=.6180339887498949
    a=right-g*(right-left); c=left+g*(right-left); pa=power(a); pc=power(c)
    for _ in range(10):
        if pa<pc: left,a,pa=a,c,pc; c=left+g*(right-left); pc=power(c)
        else: right,c,pc=c,a,pa; a=right-g*(right-left); pa=power(a)
    f=(left+right)/2
    if abs(f-expected)>55: return None
    return f,max(.25,FS/n/np.sqrt(ratio)),confidence

def trial(cn0,wpm,count=48):
    correct=wrong=missed=false=0; times=[]; errors=[]; noise_frames=0
    fs=48000; t=np.arange(int(fs*1.1))/fs; taps=firwin(81,8800,fs=fs,window='blackman'); mixer=np.exp(-2j*np.pi*12000*t)
    for _ in range(count):
        f=rng.uniform(-40,40); phi=rng.uniform(0,2*np.pi)
        dit=1.2/wpm if wpm else 0
        if wpm: key=((t>=.1)&(t<.1+3*dit))|((t>=.1+4*dit)&(t<.1+5*dit))|((t>=.1+6*dit)&(t<.1+9*dit))
        else: key=t>=.1
        # Real white noise variance 1; one-sided PSD N0=2/fs; carrier C=A²/2.
        amplitude=2*np.sqrt(10**(cn0/10)/fs)
        pcm=amplitude*key*np.cos(2*np.pi*(12000+f)*t+phi)+rng.normal(size=len(t))
        bb=lfilter(taps,1,pcm*mixer)[80::2]
        first=None; last_center=-1; expected=0
        for end in range(1200,len(bb)+1,1200):
            best=None
            for n in SIZES:
                if n>end: break
                center=(end-n/2)/FS+40/fs
                if center<=last_center: continue
                c=candidate(bb[end-n:end],expected)
                if c is None: continue
                if best is None or (abs(best[0]-c[0])<=max(8,3*best[1]) and c[1]<best[1] and c[2]>=best[2]-.12): best=(*c,center)
            if end/FS<=.1:
                noise_frames+=1
                false+=best is not None
            if best is None: continue
            last_center=best[3]; expected=best[0]; err=best[0]-f
            if first is None and end/FS>.1: first=(end/FS-.1,err)
            if end/FS>.1 and abs(err)<=10: errors.append(err)
        if first is None: missed+=1
        elif abs(first[1])<=10: correct+=1; times.append(first[0])
        else: wrong+=1
    return dict(cn0=cn0,wpm=wpm,trials=count,correct=correct,wrong=wrong,missed=missed,pre_signal_false=false,noise_frames=noise_frames,p50_ms=round(1000*np.quantile(times,.5),1) if times else None,p95_ms=round(1000*np.quantile(times,.95),1) if times else None,rmse_hz=round(float(np.sqrt(np.mean(np.square(errors)))),3) if errors else None)

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--baseline',action='store_true')
    BASELINE=parser.parse_args().baseline
    print(json.dumps([trial(c,w) for c in (15,20,25,30,35) for w in (0,25)],indent=2))
