using System;
using System.Numerics;
using System.Collections.Generic;
using System.Linq;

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
    private int ft4LastGroup = -1, ft4TrackedAxis;
    private long ft4TrackId;
    private bool ft4AxisConfirmed;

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
      var data=FilterChannel(MixChannel(bb,selectedHz,rate),filter,decimation);
      var energy=new double[data.Length+1];
      int index=0;
      foreach(var sample in data)
      {
        energy[index+1]=energy[index]+sample.Real*sample.Real+sample.Imaginary*sample.Imaginary;
        index++;
      }
      DateTime startUtc=utc.AddSeconds(-bb.Length/(2*rate)+(filter.Length-1)/(2*rate));
      if(lastFt4SyncUtc==default || (endUtc-lastFt4SyncUtc).TotalSeconds>20)
        ft4AxisConfirmed=false;
      var match = FindFt4Group(data,energy,startUtc,narrowRate,symbol);
      if (match is not { } best) return invalid;
      if(best.Ambiguous) return invalid with { Ambiguous=true };
      double hz=selectedHz+RefineFt4Group(data,narrowRate,symbol,best);
      DateTime found=startUtc.AddSeconds(best.Start/narrowRate);
      DateTime epoch=found.AddSeconds(2*symbolSeconds);
      DateTime frameUtc=found.AddSeconds(-(.048+33*best.Group*symbolSeconds));
      bool corroborated=lastFt4SyncUtc!=default && best.Group>ft4LastGroup &&
        Math.Abs((frameUtc-ft4FrameUtc).TotalSeconds)<.12 &&
        Math.Abs(hz-ft4LastHz)<Math.Max(8,20*(found-lastFt4SyncUtc).TotalSeconds);
      double confidence=Math.Clamp(.45+.55*best.Strength,0,.99);
      // One high-quality group can seed the filter; weak groups need
      // corroboration from a distinct later group, not overlapping repeats.
      if(!corroborated && !(best.Strength>=.83 && best.Coherence>=.78 && best.Purity>=.48))
        confidence=Math.Min(confidence,.85);
      if(corroborated) confidence=Math.Max(confidence,.90);
      if(confidence>=.6)
      {
        if(lastFt4SyncUtc==default || (found-lastFt4SyncUtc).TotalSeconds>20 ||
            (ft4TrackedAxis!=0 && ft4TrackedAxis!=best.Axis))
        { ft4TrackId++; ft4AxisConfirmed=false; }
        if(corroborated && ft4TrackedAxis==best.Axis) ft4AxisConfirmed=true;
        ft4TrackedAxis=best.Axis;
        lastFt4SyncUtc=found;
        ft4FrameUtc=frameUtc;
        ft4LastHz=hz;
        ft4LastGroup=best.Group;
      }
      return new(AfcSignalMode.FT4,epoch,generation,hz,Math.Max(1.5,8*(1-best.Strength)),
        confidence,confidence>=.6,WindowSeconds:4*symbolSeconds,WindowEndUtc:endUtc,
        Ft4FrameUtc:frameUtc,Ft4Axis:best.Axis,TargetTrackId:ft4TrackId);
    }

    private readonly record struct Ft4Match(int Start,int Group,int Axis,double Hz,double Score,double Purity,
      double Strength,double Coherence,double Rank,bool Ambiguous=false);

    private Ft4Match? FindFt4Group(Complex[] data,double[] energy,DateTime startUtc,double narrowRate,int symbol)
    {
      const double symbolSeconds=.048;
      int length=data.Length;
      int stride=Math.Max(1,symbol/6);
      var hypotheses=new Dictionary<(int Axis,int Group,int Lane),Ft4Match>();
      // 2.5 Hz spacing bounds phase error across the 192 ms group.
      // Retain a best representative for each distinct spectral hypothesis.
      for(int axis=-1;axis<=1;axis+=2)
      {
        if(ft4AxisConfirmed && axis!=ft4TrackedAxis)continue;
        for(int step=-40;step<=40;step++)
        {
          double f=step*2.5;
          var prefix=Ft4Prefix(data,narrowRate,axis,f);
          for(int start=0;start+4*symbol<=length;start+=stride)
          {
            DateTime groupUtc=startUtc.AddSeconds(start/narrowRate);
            if(lastFt4SyncUtc!=default && groupUtc<=lastFt4SyncUtc.AddMilliseconds(100)) continue;
            double totalEnergy=energy[start+4*symbol]-energy[start];
            if(totalEnergy<=1e-15)continue;
            for(int g=0;g<4;g++)
            {
              DateTime frame=groupUtc.AddSeconds(-(.048+33*g*symbolSeconds));
              double slotPhase=(frame.Ticks%75_000_000)/10_000_000.0;
              if(slotPhase>1.2 && slotPhase<6.3)continue;
              if(lastFt4SyncUtc!=default && ft4LastGroup>=0 &&
                  (groupUtc-lastFt4SyncUtc).TotalSeconds<5 &&
                  (Math.Abs((frame-ft4FrameUtc).TotalSeconds)>.12 || g<=ft4LastGroup))continue;
              var fit=ScoreFt4Group(prefix,energy,new(start,symbol,axis,g,f,totalEnergy));
              if(fit is not { } candidate)continue;
              double dt=slotPhase>3.75?slotPhase-7.5:slotPhase;
              // A selected frequency lane is a prior, not a license for
              // the strongest adjacent signal to take over.
              double rank=candidate.Score*Math.Exp(-.5*Math.Pow(f/32,2)-.5*Math.Pow((dt-.25)/.60,2));
              candidate=candidate with { Rank=rank };
              var key=(axis,g,(int)Math.Round(f/10));
              if(!hypotheses.TryGetValue(key,out var old)||rank>old.Rank)hypotheses[key]=candidate;
            }
          }
        }
      }
      if(hypotheses.Count==0)return null;
      var best=hypotheses.Values.OrderByDescending(x=>x.Rank).First();
      // Adjacent samples of the same peak are not competing targets.
      // A distinct mirror/lane with similar evidence is an ambiguity.
      bool ambiguous=hypotheses.Values.Any(x=>x.Rank>=.90*best.Rank &&
        (Math.Abs(x.Hz-best.Hz)>=20 || x.Axis!=best.Axis || x.Group!=best.Group));
      return best with { Ambiguous=ambiguous };
    }

    private static Complex[][] Ft4Prefix(Complex[] data,double rate,int axis,double hz)
    {
      var prefix=new Complex[4][];
      for(int tone=0;tone<4;tone++)
      {
        var p=prefix[tone]=new Complex[data.Length+1];
        Complex oscillator=Complex.One;
        Complex rotation=Complex.FromPolarCoordinates(1,-2*Math.PI*(hz+axis*tone/.048)/rate);
        int i=0;
        foreach(var sample in data){p[i+1]=p[i]+sample*oscillator;oscillator*=rotation;i++;}
      }
      return prefix;
    }

    private readonly record struct Ft4SearchPoint(int Start,int Symbol,int Axis,int Group,double Hz,double Energy);

    private static Ft4Match? ScoreFt4Group(Complex[][] prefix,double[] energy,Ft4SearchPoint point)
    {
      var (start,symbol,axis,group,hz,totalEnergy)=point;
      int inset=symbol/4,width=symbol-2*inset;
      double wanted=0,total=0,centralEnergy=0;
      Complex coherent=Complex.Zero;
      Complex rotation=Complex.FromPolarCoordinates(1,2*Math.PI*axis*(start%symbol)/(double)symbol);
      Complex rotation2=rotation*rotation;
      for(int j=0;j<4;j++)
      {
        int lo=start+j*symbol+inset,hi=lo+width;
        double symbolEnergy=energy[hi]-energy[lo];
        if(symbolEnergy<totalEnergy*.06)return null;
        centralEnergy+=symbolEnergy;
        int expected=Ft4Costas[group][j];
        double localMax=0,localWanted=0;
        for(int tone=0;tone<4;tone++)
        {
          Complex v=prefix[tone][hi]-prefix[tone][lo];
          double power=v.Real*v.Real+v.Imaginary*v.Imaginary;
          total+=power;localMax=Math.Max(localMax,power);
          if(tone==expected)
          {
            localWanted=power;
            coherent+=v*(tone switch {0=>Complex.One,1=>rotation,2=>rotation2,_=>rotation2*rotation});
          }
        }
        if(localWanted<.80*localMax)return null;
        wanted+=localWanted;
      }
      double purity=wanted/Math.Max(1e-18,total);
      double strength=wanted/Math.Max(1e-18,width*centralEnergy);
      double coherence=(coherent.Real*coherent.Real+coherent.Imaginary*coherent.Imaginary)/Math.Max(1e-18,4*wanted);
      if(purity<.44||strength<.42||coherence<.52)return null;
      double score=strength*purity*Math.Sqrt(coherence);
      return new(start,group,axis,hz,score,purity,strength,coherence,0);
    }

    private static double RefineFt4Group(Complex[] data,double narrowRate,int symbol,Ft4Match match)
    {
      const double symbolSeconds=.048;
      int inset=symbol/4,width=symbol-2*inset;
      // Refine the frequency on the winning Costas group; no decoding required.
      double RefinePower(double f)
      {
        double sum=0;
        Complex coherent=Complex.Zero;
        for(int j=0;j<4;j++)
        {
          Complex rot=Complex.FromPolarCoordinates(1,-2*Math.PI*(f+match.Axis*Ft4Costas[match.Group][j]/symbolSeconds)/narrowRate);
          Complex osc=Complex.One, acc=Complex.Zero;
          int lo=match.Start+j*symbol+inset;
          for(int i=0;i<width;i++){acc+=data[lo+i]*osc;osc*=rot;}
          sum+=acc.Real*acc.Real+acc.Imaginary*acc.Imaginary;
          // Each tone spans an integer number of cycles per symbol.
          // Remove common CFO evolution between symbol starts.
          coherent+=acc*Complex.FromPolarCoordinates(1,-2*Math.PI*(f*j*symbol/narrowRate+
            match.Axis*Ft4Costas[match.Group][j]*inset/(double)symbol));
        }
        double cp=(coherent.Real*coherent.Real+coherent.Imaginary*coherent.Imaginary)/4;
        return .65*cp+.35*sum;
      }
      double left=match.Hz-2.5,right=match.Hz+2.5;
      for(int k=0;k<10;k++)
      {
        double a=(2*left+right)/3,b=(left+2*right)/3;
        if(RefinePower(a)<RefinePower(b)) left=a;else right=b;
      }
      return (left+right)/2;
    }
  }
}
