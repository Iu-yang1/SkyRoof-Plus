using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  // Indexed PCM windows from either desktop or Station. Only the previously
  // unseen suffix is mixed and filtered. A generation change or missing
  // interval resets FIR/NCO state instead of inventing samples.
  internal sealed class AfcStreamingDdc
  {
    private readonly double[] taps;
    private readonly Complex[] history;
    private readonly Complex[] ring = new Complex[48000];
    private readonly Complex phaseStep;
    private readonly bool quarterCycle;
    private Complex phase;
    private int head, filled, write, used;
    private long generation = long.MinValue, next, origin, lastOutput;

    internal AfcStreamingDdc(double[] taps, int sampleRate, double ifHz)
    {
      this.taps = taps;
      history = new Complex[taps.Length];
      phaseStep = Complex.FromPolarCoordinates(1, -2*Math.PI*ifHz/sampleRate);
      quarterCycle = Math.Abs(ifHz*4-sampleRate)<1e-7;
    }

    private void Reset(long start, long version)
    {
      generation=version;
      origin=next=start;
      head=filled=write=used=0;
      phase=Complex.One;
      lastOutput=long.MinValue;
    }

    internal Complex[] ReadWindow(ReadOnlySpan<float> pcm, long end, long version)
    {
      long start=end-pcm.Length;
      if (generation!=version || next<start || next>end) Reset(start,version);
      int skip=checked((int)(next-start));
      for (int i=skip;i<pcm.Length;i++,next++)
      {
        Complex mixed;
        if (quarterCycle)
          mixed=((next-origin)&3) switch
          {
            0=>new(pcm[i],0),1=>new(0,-pcm[i]),2=>new(-pcm[i],0),_=>new(0,pcm[i])
          };
        else
        {
          mixed=pcm[i]*phase;
          phase*=phaseStep;
          if (((next-origin)&4095)==4095) phase/=phase.Magnitude;
        }
        history[head]=mixed;
        head=(head+1)%history.Length;
        filled=Math.Min(filled+1,history.Length);
        if (filled<history.Length || ((next-origin)&1)!=0) continue;
        Complex sum=Complex.Zero;
        int p=head;
        for(int k=0;k<taps.Length;k++)
        {
          if (--p<0) p=history.Length-1;
          sum+=history[p]*taps[k];
        }
        ring[write]=sum;
        write=(write+1)%ring.Length;
        used=Math.Min(used+1,ring.Length);
        lastOutput=next;
      }
      // Only outputs whose entire FIR support lies in this analysis window.
      long firstAllowed=start+taps.Length-1;
      if (used==0 || lastOutput<firstAllowed) return Array.Empty<Complex>();
      int count=(int)Math.Min(used,(lastOutput-firstAllowed)/2+1);
      var result=new Complex[count];
      int pos=(write-count+ring.Length)%ring.Length;
      for (int i=0;i<count;i++) result[i]=ring[(pos+i)%ring.Length];
      return result;
    }
  }
}
