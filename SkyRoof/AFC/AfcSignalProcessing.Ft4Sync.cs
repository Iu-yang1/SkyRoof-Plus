using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // FT4 channel-symbol sequences and group spacing are protocol facts
    // from the WSJT-X user guide / Franke et al., QEX July/August 2020.
    private static readonly int[][] Ft4Costas =
      { new[] {0,1,3,2}, new[] {1,0,2,3}, new[] {2,3,1,0}, new[] {3,2,0,1} };
    private DateTime lastFt4SyncUtc;
    private DateTime ft4FrameUtc;
    private double ft4LastHz;
    private int ft4LastGroup = -1;

    private AfcObservation EstimateFt4Sync(Complex[] bb, DateTime utc,
      long generation, double selectedHz)
    {
      const double symbolSeconds = .048;
      double rate = sampleRate / 2.0;
      int decimation = Math.Max(1,(int)Math.Round(rate/2000));
      double narrowRate = rate/decimation;
      int symbol = (int)Math.Round(narrowRate*symbolSeconds);
      DateTime endUtc = utc.AddSeconds(bb.Length/(2*rate));
      var invalid = new AfcObservation(AfcSignalMode.FT4,utc,generation,0,9999,0,false,
        WindowEndUtc:endUtc);
      if (bb.Length < 4*symbolSeconds*rate+257) return invalid;

      // Narrow DDC, decimate only valid FIR outputs; no AF Hilbert ambiguity.
      var filter = LowPass(257,450,rate);
      var shifted = new Complex[bb.Length];
      Complex phase=Complex.One;
      Complex step=Complex.FromPolarCoordinates(1,-2*Math.PI*selectedHz/rate);
      for (int i=0;i<bb.Length;i++) { shifted[i]=bb[i]*phase; phase*=step; }
      int length=(shifted.Length-filter.Length)/decimation+1;
      var data=new Complex[length];
      var energy=new double[length+1];
      for(int i=0;i<length;i++)
      {
        Complex sum=Complex.Zero;
        for(int k=0;k<filter.Length;k++) sum+=shifted[i*decimation+k]*filter[k];
        data[i]=sum;
        energy[i+1]=energy[i]+sum.Real*sum.Real+sum.Imaginary*sum.Imaginary;
      }
      DateTime startUtc=utc.AddSeconds(-bb.Length/(2*rate)+(filter.Length-1)/(2*rate));
      int inset=symbol/4, width=symbol-2*inset;
      int stride=Math.Max(1,symbol/6);
      double bestScore=0,bestRank=0,bestHz=0,bestPurity=0;
      int bestStart=-1,bestGroup=-1,bestAxis=1;
      // Noncoherent matched-symbol bank: prefix sums evaluate all temporal
      // offsets without re-correlating the same samples for each start.
      for(int axis=-1;axis<=1;axis+=2)
      for(int f=-100;f<=100;f+=5)
      {
        var prefix=new Complex[4][];
        for(int tone=0;tone<4;tone++)
        {
          var p=prefix[tone]=new Complex[length+1];
          Complex oscillator=Complex.One;
          Complex rotation=Complex.FromPolarCoordinates(1,-2*Math.PI*(f+axis*tone/symbolSeconds)/narrowRate);
          for(int i=0;i<length;i++) { p[i+1]=p[i]+data[i]*oscillator; oscillator*=rotation; }
        }
        for(int start=0;start+4*symbol<=length;start+=stride)
        {
          DateTime groupUtc=startUtc.AddSeconds(start/narrowRate);
          if(lastFt4SyncUtc!=default && groupUtc<=lastFt4SyncUtc.AddMilliseconds(100)) continue;
          double totalEnergy=energy[start+4*symbol]-energy[start];
          if(totalEnergy<=1e-15) continue;
          for(int g=0;g<4;g++)
          {
            // 7.5-second UTC frame prior, generous one-second DT window.
            DateTime frame=groupUtc.AddSeconds(-(.048+33*g*symbolSeconds));
            double slotPhase=(frame.Ticks%75_000_000)/10_000_000.0;
            if(slotPhase>1.2 && slotPhase<6.3) continue;
            if(lastFt4SyncUtc!=default && ft4LastGroup>=0 &&
                (groupUtc-lastFt4SyncUtc).TotalSeconds<5 &&
                (Math.Abs((frame-ft4FrameUtc).TotalSeconds)>.12 || g<=ft4LastGroup)) continue;
            double wanted=0,total=0;
            bool complete=true;
            for(int j=0;j<4;j++)
            {
              int lo=start+j*symbol+inset,hi=lo+width;
              double symbolEnergy=energy[hi]-energy[lo];
              if(symbolEnergy<totalEnergy*.06) { complete=false; break; }
              double localWanted=0,localTotal=0,localMax=0;
              for(int tone=0;tone<4;tone++)
              {
                Complex v=prefix[tone][hi]-prefix[tone][lo];
                double p=v.Real*v.Real+v.Imaginary*v.Imaginary;
                localTotal+=p;localMax=Math.Max(localMax,p);
                if(tone==Ft4Costas[g][j]) localWanted=p;
              }
              if(localWanted<.80*localMax) { complete=false; break; }
              wanted+=localWanted;total+=localTotal;
            }
            if(!complete) continue;
            double purity=wanted/Math.Max(1e-18,total);
            double strength=wanted/(width*totalEnergy);
            if(purity<.44 || strength<.20) continue;
            double score=strength*purity;
            // Mirrored tone order and group permutations can yield near-
            // equivalent peaks displaced by three tone spacings. Rank
            // using the operator/track frequency prior and UTC slot prior.
            double dt=Math.Min(slotPhase,7.5-slotPhase);
            double rank=score*Math.Exp(-.5*Math.Pow(f/60.0,2)-.5*Math.Pow(dt/.6,2));
            if(rank>bestRank)
            { bestRank=rank;bestScore=score;bestPurity=purity;bestHz=f;bestStart=start;bestGroup=g;bestAxis=axis; }
          }
        }
      }
      if(bestStart<0) return invalid;
      // Refine the frequency on the winning Costas group; no decoding required.
      double RefinePower(double f)
      {
        double sum=0;
        for(int j=0;j<4;j++)
        {
          Complex rot=Complex.FromPolarCoordinates(1,-2*Math.PI*(f+bestAxis*Ft4Costas[bestGroup][j]/symbolSeconds)/narrowRate);
          Complex osc=Complex.One, acc=Complex.Zero;
          int lo=bestStart+j*symbol+inset;
          for(int i=0;i<width;i++){acc+=data[lo+i]*osc;osc*=rot;}
          sum+=acc.Real*acc.Real+acc.Imaginary*acc.Imaginary;
        }
        return sum;
      }
      double left=bestHz-5,right=bestHz+5;
      for(int k=0;k<10;k++)
      {
        double a=(2*left+right)/3,b=(left+2*right)/3;
        if(RefinePower(a)<RefinePower(b)) left=a;else right=b;
      }
      double hz=selectedHz+(left+right)/2;
      DateTime found=startUtc.AddSeconds(bestStart/narrowRate);
      DateTime epoch=found.AddSeconds(2*symbolSeconds);
      DateTime frameUtc=found.AddSeconds(-(.048+33*bestGroup*symbolSeconds));
      bool corroborated=lastFt4SyncUtc!=default && bestGroup>ft4LastGroup &&
        Math.Abs((frameUtc-ft4FrameUtc).TotalSeconds)<.12 &&
        Math.Abs(hz-ft4LastHz)<Math.Max(8,20*(found-lastFt4SyncUtc).TotalSeconds);
      double confidence=Math.Clamp(.55+bestScore*.7,0,.98);
      // One high-quality group can seed the filter; weak groups need
      // corroboration from a distinct later group, not overlapping repeats.
      if(!corroborated && !(bestPurity>=.48 && bestScore>=.36))
        confidence=Math.Min(confidence,.85);
      if(confidence>=.6)
      {
        lastFt4SyncUtc=found;
        ft4FrameUtc=frameUtc;
        ft4LastHz=hz;
        ft4LastGroup=bestGroup;
      }
      return new(AfcSignalMode.FT4,epoch,generation,hz,Math.Max(1,5*(1-bestPurity)),
        confidence,confidence>=.6,WindowSeconds:4*symbolSeconds,WindowEndUtc:endUtc,
        Ft4FrameUtc:frameUtc,Ft4Axis:bestAxis);
    }
  }
}
