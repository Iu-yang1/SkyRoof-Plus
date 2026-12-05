"""Independent complex-baseband checks, not production PCM/CAT acceptance."""
import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.signal.windows import tukey

FS = 24000
N = 4096
T = np.arange(4*N)/FS
F = np.fft.fftshift(np.fft.fftfreq(N, 1/FS))
BIN = FS/N
MID = round(-1800/BIN)+N//2
SHIFTS = np.arange(-round(750/BIN), round(750/BIN)+1, 2)
RADIUS = np.arange(round(100/BIN), round(5300/BIN)+1, 4)
LEFT = MID+SHIFTS[:, None]-RADIUS
RIGHT = MID+SHIFTS[:, None]+RADIUS

def fm_fit(power):
    power = gaussian_filter1d(power, 2)
    floor = np.quantile(power[abs(F)<8000], .25)/.78
    v = np.log1p(np.maximum(0, power/floor-1))
    l, r = v[LEFT], v[RIGHT]
    active = (l+r)>1
    paired = (np.minimum(l,r)>.75)&active
    loss = np.sum(np.minimum((l-r)**2,1)*active,axis=1)/np.maximum(1,active.sum(axis=1))
    coverage = paired.sum(axis=1)/np.maximum(1,active.sum(axis=1))
    loss = np.where((paired.sum(axis=1)>=10)&(coverage>=.32),loss,np.inf)
    k = np.argmin(loss)
    if not np.isfinite(loss[k]) or loss[k]>.65 or k in (0,len(loss)-1):
        return None
    if np.min(loss[abs(SHIFTS-SHIFTS[k])*BIN>60])-loss[k]<.025:
        return None
    return SHIFTS[k]*BIN

def fm_trial(seed,snr,dev,neighbor,present):
    rng = np.random.default_rng(seed)
    offset = rng.uniform(-500,500)
    amplitude = np.sqrt(6000/FS*10**(snr/10))
    x = (rng.normal(size=len(T))+1j*rng.normal(size=len(T)))/np.sqrt(2)
    if present:
        x += amplitude*np.exp(2j*np.pi*((-1800+offset)*T+dev*(.6*np.sin(2*np.pi*300*T)/(2*np.pi*300)+.4*np.sin(2*np.pi*700*T)/(2*np.pi*700))))
    if neighbor:
        x += amplitude*np.sqrt(10)*np.exp(2j*np.pi*(3000*T+1200*np.sin(2*np.pi*440*T)/(2*np.pi*440)))
    p = abs(np.fft.fftshift(np.fft.fft(x.reshape(4,N)*np.hanning(N),axis=1),axes=1))**2
    a,b = fm_fit(p[:2].mean(axis=0)),fm_fit(p[2:].mean(axis=0))
    return None if a is None or b is None or abs(a-b)>45 else (a+b)/2-offset

def cw_trials(cn, neighbor=None, present=True, seed_base=31000):
    n=32768
    fft=n*4
    t=np.arange(n)/FS
    k=t%.48
    mask=(k<.144)|((k>=.192)&(k<.24))|((k>=.288)&(k<.432))
    frequency=np.fft.fftfreq(fft,1/FS)
    bins=np.flatnonzero(abs(frequency)<=55)
    refs=np.r_[np.arange(12,204,4),-np.arange(12,204,4)]
    result=[]
    for win in [np.hanning(n),tukey(n,.25)]:
        errors=[]
        for seed in range(seed_base,seed_base+120):
            rng=np.random.default_rng(seed)
            f=rng.uniform(-40,40)
            x=(rng.normal(size=n)+1j*rng.normal(size=n))/np.sqrt(2)
            if present and cn is not None:
                x+=np.sqrt(10**(cn/10)/FS)*mask*np.exp(2j*np.pi*f*t)
            if neighbor is not None:
                x+=np.sqrt(10**(25/10)/FS)*np.roll(mask,3000)*np.exp(2j*np.pi*neighbor*t)
            p=abs(np.fft.fft(x*win,fft))**2
            k=bins[np.argmax(p[bins])]
            floor=np.median(p[(k+refs)%fft])/np.log(2)
            if p[k]/floor>=16 and p[k]>=p.max()*.0001:
                errors.append(frequency[k]-f)
        result.append((len(errors),sum(not present or cn is None or abs(e)>10 for e in errors)))
    return result

if __name__=="__main__":
    for snr in [-5,5,15,25]:
        for dev in [1500,5000]:
            for neighbor in [False,True]:
                e=[v for seed in range(48) if (v:=fm_trial(seed,snr,dev,neighbor,True)) is not None]
                print("FM",snr,dev,neighbor,len(e),sum(abs(x)>100 for x in e),np.sqrt(np.mean(np.square(e))) if e else None)
        for neighbor in [False,True]:
            print("FM absent",snr,neighbor,sum(fm_trial(seed+1000,snr,5000,neighbor,False) is not None for seed in range(200)))
    for cn in [None,15,20]:
        print("CW",cn,cw_trials(cn))
    for neighbor in [100,120]:
        for present in [False,True]:
            print("CW adjacent",neighbor,present,cw_trials(15,neighbor,present,32000))
