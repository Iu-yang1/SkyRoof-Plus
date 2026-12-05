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
    private double ft4LastReceiverCoordinate=double.NaN;
    private int ft4LastGroup = -1, ft4TrackedAxis;
    private long ft4TrackId;
    private bool ft4AxisConfirmed,ft4FrameConfirmed,ft4Provisional;
    private double ft4LastRank;
    private int ft4SpectrumAxis;

    // Use the same known RF/IF convention as the servo. Reversed Costas
    // pairs otherwise alias a neighboring physical lane into ours.
    // Zero retains the original dual-axis search for unconfigured sources.
    public void SetFt4SpectrumAxis(int axis)
    {
      int next=axis is 1 or -1?axis:0;
      if(next==ft4SpectrumAxis)return;
      ft4SpectrumAxis=next;
      if(next!=0&&ft4TrackedAxis!=0&&next!=ft4TrackedAxis)
      {
        lastFt4SyncUtc=default;ft4AxisConfirmed=ft4FrameConfirmed=ft4Provisional=false;
        lastFt4PayloadEndUtc=default;ft4ReceiverHistory.Clear();
      }
    }

    private AfcObservation EstimateFt4Sync(Complex[] bb, DateTime utc,
      long generation, double selectedHz,bool hasPrediction,double receiverCoordinateHz=double.NaN)
    {
      const double symbolSeconds = .048;
      double rate = sampleRate / 2.0;
      int decimation = Math.Max(1,(int)Math.Round(rate/2000));
      double narrowRate = rate/decimation;
      int symbol = (int)Math.Round(narrowRate*symbolSeconds);
      DateTime endUtc = utc.AddSeconds(bb.Length/(2*rate));
      var invalid = new AfcObservation(AfcSignalMode.FT4,utc,generation,0,9999,0,false,
        WindowEndUtc:endUtc);
      RecordFt4ReceiverCoordinate(endUtc,receiverCoordinateHz);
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
      {
        ft4AxisConfirmed=false;
        ft4FrameConfirmed=false;
        ft4Provisional=false;
        ft4LastReceiverCoordinate=double.NaN;
      }
      var window=new Ft4NarrowWindow(data,energy,startUtc,narrowRate,symbol,selectedHz,receiverCoordinateHz);
      var (match,reseed)=FindFt4Acquisition(window,endUtc);
      if(match is not { } best)return EstimateFt4Payload(window,invalid);
      return ApplyFt4Group(window,best,reseed,invalid);
    }

    private readonly record struct Ft4NarrowWindow(Complex[] Data,double[] Energy,DateTime StartUtc,
      double Rate,int Symbol,double SelectedHz,double ReceiverCoordinateHz);

    private (Ft4Match? Match,bool Reseed) FindFt4Acquisition(Ft4NarrowWindow window,DateTime endUtc)
    {
      var match = FindFt4Group(window.Data,window.Energy,window.StartUtc,window.Rate,window.Symbol);
      bool reseed=false;
      // A weak provisional timing hypothesis must not imprison the
      // selected signal for a whole slot. Search a later independent
      // physical group when the established timing produces no match.
      if(match==null&&ft4Provisional&&!ft4FrameConfirmed&&lastFt4SyncUtc!=default&&
          (endUtc-lastFt4SyncUtc).TotalSeconds is >=1.5 and <=5.1)
      {
        var alternative=FindFt4Group(window.Data,window.Energy,window.StartUtc,window.Rate,window.Symbol,true);
        if(alternative is { Ambiguous:false } a&&a.Rank>=.8*ft4LastRank)
        {match=a;reseed=true;}
      }
      return (match,reseed);
    }

    private AfcObservation ApplyFt4Group(Ft4NarrowWindow window,Ft4Match best,bool reseed,AfcObservation invalid)
    {
      const double symbolSeconds=.048;
      DateTime endUtc=invalid.WindowEndUtc;
      if(best.Ambiguous) return invalid with { Ambiguous=true };
      double hz=window.SelectedHz+RefineFt4Group(window.Data,window.Rate,window.Symbol,best);
      if(!VerifyFt4LaneEvidence(window,best,hz-window.SelectedHz))return invalid with { Ambiguous=true };
      DateTime found=window.StartUtc.AddSeconds(best.Start/window.Rate);
      DateTime epoch=found.AddSeconds(2*symbolSeconds);
      double support=4*symbolSeconds+256/(sampleRate/2.0)+80.0/sampleRate;
      if(!TryFt4ApertureCoordinate(epoch,support,window.ReceiverCoordinateHz,out double apertureCoordinate))
        return invalid;
      DateTime frameUtc=found.AddSeconds(-(.048+33*best.Group*symbolSeconds));
      bool sameFrame=lastFt4SyncUtc!=default && Math.Abs((frameUtc-ft4FrameUtc).TotalSeconds)<.12;
      bool revisit=IsFt4ProvisionalRevisit(found,endUtc);
      // Overlapping PCM may finish the first aperture after an earlier,
      // partial match. A superior replacement must restart RF evidence,
      // not count as an independent group or corroborate its own axis.
      if(revisit&&best.Rank<1.20*ft4LastRank)return invalid;
      double elapsed=(found-lastFt4SyncUtc).TotalSeconds;
      double translated=ft4LastHz;
      if(double.IsFinite(apertureCoordinate)&&double.IsFinite(ft4LastReceiverCoordinate))
        translated+=apertureCoordinate-ft4LastReceiverCoordinate;
      bool frequencyConsistent=lastFt4SyncUtc!=default && elapsed>0 &&
        Math.Abs(hz-translated)<=Math.Max(8,20*elapsed) + 3;
      // Only independent observations can confirm an axis; the RF predictor
      // was built from earlier groups and cannot corroborate itself.
      bool corroborated=!revisit&&!reseed&&sameFrame&&best.Group>ft4LastGroup&&frequencyConsistent&&ft4TrackedAxis==best.Axis;
      if(sameFrame&&!corroborated&&!revisit&&!reseed)
        return invalid with { Ambiguous=true };
      double confidence=Math.Clamp(.45+.55*best.Strength,0,.99);
      // One high-quality group can seed the filter; weak groups need
      // corroboration from a distinct later group, not overlapping repeats.
      bool mirrorOutsideLane=ft4SpectrumAxis==0&&!ft4AxisConfirmed&&
        Math.Abs(best.Hz+best.Axis*62.5)>100;
      bool strong=best.Strength>=.83 && best.Coherence>=.78 && best.Purity>=.48 && !mirrorOutsideLane;
      if(!corroborated && !strong)confidence=Math.Min(confidence,.85);
      if(corroborated) confidence=Math.Max(confidence,.90);
      if(confidence>=.6)
      {
        if(revisit || reseed || lastFt4SyncUtc==default || (found-lastFt4SyncUtc).TotalSeconds>20 ||
            (ft4TrackedAxis!=0 && ft4TrackedAxis!=best.Axis) ||
            ((found-lastFt4SyncUtc).TotalSeconds<5 && (!sameFrame||!frequencyConsistent)))
        { ft4TrackId++; ft4AxisConfirmed=false; lastFt4PayloadEndUtc=default; }
        if(!sameFrame||revisit||reseed)ft4FrameConfirmed=false;
        if(corroborated)ft4AxisConfirmed=ft4FrameConfirmed=true;
        ft4Provisional=!ft4FrameConfirmed&&!strong;
        ft4LastRank=best.Rank;
        ft4TrackedAxis=best.Axis;
        lastFt4SyncUtc=found;
        // Preserve the common symbol clock instead of shifting the payload
        // aperture by every noisy individual Costas timing estimate.
        ft4FrameUtc=corroborated&&!revisit
          ?ft4FrameUtc.AddTicks((frameUtc-ft4FrameUtc).Ticks/4):frameUtc;
        ft4LastHz=hz;
        ft4LastReceiverCoordinate=apertureCoordinate;
        ft4LastGroup=best.Group;
      }
      return new(AfcSignalMode.FT4,epoch,invalid.Generation,hz,Math.Max(1.5,8*(1-best.Strength)),
        confidence,confidence>=.6,WindowSeconds:support,WindowEndUtc:endUtc,
        Ft4FrameUtc:ft4FrameUtc,Ft4Axis:best.Axis,TargetTrackId:ft4TrackId);
    }

    private readonly record struct Ft4Match(int Start,int Group,int Axis,double Hz,double Score,double Purity,
      double Strength,double Coherence,double Rank,bool Ambiguous=false);

    private Ft4Match? FindFt4Group(Complex[] data,double[] energy,DateTime startUtc,double narrowRate,int symbol,bool restart=false)
    {
      int stride=Math.Max(1,symbol/6);
      var points=Ft4TimePoints(energy,startUtc,narrowRate,symbol,stride,restart);
      // No synchronization aperture is present between the known groups;
      // avoid an expensive full frequency bank during payload tracking.
      if(points.Count==0)return null;
      var hypotheses=new Dictionary<(int Axis,int Group,int Lane),Ft4Match>();
      double noisePower=Ft4MatchedNoise(data,narrowRate,symbol/2);
      for(int axis=-1;axis<=1;axis+=2)
      {
        if(ft4SpectrumAxis!=0&&axis!=ft4SpectrumAxis)continue;
        if(ft4AxisConfirmed && axis!=ft4TrackedAxis)continue;
        for(int step=-72;step<=72;step++)
        {
          double f=step*2.5;
          double frequencyWeight=Math.Exp(-.5*Math.Pow(f/32,2));
          var prefix=Ft4Prefix(data,narrowRate,axis,f);
          foreach(var point in points)
          {
            var fit=ScoreFt4Group(prefix,energy,
              new(point.Start,symbol,axis,point.Group,f,point.Energy,noisePower));
            if(fit is not { } candidate)continue;
            double rank=candidate.Score*frequencyWeight*point.TimeWeight;
            candidate=candidate with { Rank=rank };
            var key=(axis,point.Group,(int)Math.Round(f/10));
            if(!hypotheses.TryGetValue(key,out var old)||candidate.Score>old.Score)hypotheses[key]=candidate;
          }
        }
      }
      var peaks=hypotheses.Values.Where(x=>!hypotheses.Values.Any(y=>
        x.Axis==y.Axis&&x.Group==y.Group&&Math.Abs(x.Start-y.Start)<=stride&&
        Math.Abs(x.Hz-y.Hz)<=12.5&&y.Score>x.Score)).ToArray();
      var eligible=peaks.Where(x=>Math.Abs(x.Hz)<=100).OrderByDescending(x=>x.Rank).ToArray();
      if(eligible.Length==0)return null;
      var best=eligible[0];
      // Adjacent samples of the same peak are not competing targets.
      // A distinct mirror/lane with similar evidence is an ambiguity.
      bool ambiguous=peaks.Any(x=>x.Rank>=.90*best.Rank &&
        (Math.Abs(x.Hz-best.Hz)>=20 || x.Axis!=best.Axis || x.Group!=best.Group));
      // The wider bank can identify a stronger physical waveform outside
      // the selected lane whose reversed tone order aliases into it.
      double physical=best.Hz+best.Axis*31.25;
      double timeEvidence=best.Rank*Math.Exp(.5*Math.Pow(best.Hz/32,2));
      ambiguous|=peaks.Any(x=>Math.Abs(x.Hz)>100 && x.Axis!=best.Axis &&
        Math.Abs(x.Start-best.Start)<=2*stride && Math.Abs(x.Hz+x.Axis*31.25-physical)<=10 &&
        x.Rank*Math.Exp(.5*Math.Pow(x.Hz/32,2))>=.95*timeEvidence);
      return best with { Ambiguous=ambiguous };
    }

    private readonly record struct Ft4TimePoint(int Start,int Group,double Energy,double TimeWeight);

    private List<Ft4TimePoint> Ft4TimePoints(double[] energy,DateTime startUtc,double rate,int symbol,int stride,bool restart)
    {
      const double symbolSeconds=.048;
      var points=new List<Ft4TimePoint>();
      for(int start=0;start+4*symbol<energy.Length;start+=stride)
      {
        DateTime groupUtc=startUtc.AddSeconds(start/rate);
        DateTime windowEnd=startUtc.AddSeconds((energy.Length-1)/rate);
        bool revisit=IsFt4ProvisionalRevisit(groupUtc,windowEnd);
        if(restart&&groupUtc<lastFt4SyncUtc.AddSeconds(1.3))continue;
        if(lastFt4SyncUtc!=default&&groupUtc<=lastFt4SyncUtc.AddMilliseconds(100)&&!revisit)continue;
        double totalEnergy=energy[start+4*symbol]-energy[start];
        if(totalEnergy<=1e-15)continue;
        for(int g=0;g<4;g++)
        {
          DateTime frame=groupUtc.AddSeconds(-(.048+33*g*symbolSeconds));
          double slotPhase=(frame.Ticks%75_000_000)/10_000_000.0;
          if(slotPhase>1.2&&slotPhase<6.3)continue;
          if(!restart&&!revisit&&!IsFt4GroupTimeCompatible(frame,g))continue;
          double dt=slotPhase>3.75?slotPhase-7.5:slotPhase;
          double weight=Math.Exp(-.5*Math.Pow((dt-.25)/.60,2));
          if(ft4FrameConfirmed&&Math.Abs((frame-ft4FrameUtc).TotalSeconds)<.12)
            weight*=Math.Exp(-.5*Math.Pow((frame-ft4FrameUtc).TotalSeconds/.024,2));
          points.Add(new(start,g,totalEnergy,weight));
        }
      }
      return points;
    }

    private bool IsFt4ProvisionalRevisit(DateTime groupUtc,DateTime windowEnd)
    {
      return ft4Provisional&&!ft4FrameConfirmed&&lastFt4SyncUtc!=default&&
        Math.Abs((groupUtc-lastFt4SyncUtc).TotalSeconds)<=.14&&
        (windowEnd-lastFt4SyncUtc).TotalSeconds<=.50;
    }

    private bool IsFt4GroupTimeCompatible(DateTime frame,int group)
    {
      if(lastFt4SyncUtc==default)return true;
      const long slotTicks=75_000_000;
      long slot=(frame.Ticks+slotTicks/2)/slotTicks;
      long previousSlot=(ft4FrameUtc.Ticks+slotTicks/2)/slotTicks;
      if(slot<previousSlot)return false;
      if(slot>previousSlot)return true;
      return group>ft4LastGroup && Math.Abs((frame-ft4FrameUtc).TotalSeconds)<=.12;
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

    private readonly record struct Ft4SearchPoint(int Start,int Symbol,int Axis,int Group,double Hz,double Energy,double NoisePower);

    private static Ft4Match? ScoreFt4Group(Complex[][] prefix,double[] energy,Ft4SearchPoint point)
    {
      var (start,symbol,axis,group,hz,totalEnergy,noisePower)=point;
      int inset=symbol/4,width=symbol-2*inset;
      double wanted=0,total=0;
      Complex coherent=Complex.Zero;
      Complex rotation=Complex.FromPolarCoordinates(1,2*Math.PI*axis*(start%symbol)/(double)symbol);
      Complex rotation2=rotation*rotation;
      for(int j=0;j<4;j++)
      {
        int lo=start+j*symbol+inset,hi=lo+width;
        double symbolEnergy=energy[hi]-energy[lo];
        if(symbolEnergy<totalEnergy*.06)return null;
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
      double coherentPower=(coherent.Real*coherent.Real+coherent.Imaginary*coherent.Imaginary)/4;
      double coherence=coherentPower/Math.Max(1e-18,wanted);
      double matchedSnr=coherentPower/noisePower;
      // Under complex Gaussian noise the coherent matched statistic has
      // exponential tails. Require >16 before the search-volume and
      // independent-group checks; don't normalize by the neighbor's power.
      double strength=Math.Clamp((matchedSnr-4)/(matchedSnr+12),0,1);
      if(purity<.44||matchedSnr<16||coherence<.52)return null;
      double score=strength*purity*Math.Sqrt(coherence);
      return new(start,group,axis,hz,score,purity,strength,coherence,0);
    }

    private static double Ft4MatchedNoise(Complex[] data,double rate,int width)
    {
      var reference=new List<double>();
      // Reference frequencies outside both the selected and neighboring
      // four-tone lanes, within the narrow DDC passband. Multiple time
      // blocks and median protect against isolated reference contamination.
      for(int f=250;f<=350;f+=25)
      for(int sign=-1;sign<=1;sign+=2)
      {
        Complex rotation=Complex.FromPolarCoordinates(1,-2*Math.PI*sign*f/rate);
        for(int start=0;start+width<=data.Length;start+=width)
        {
          Complex sum=Complex.Zero,osc=Complex.One;
          for(int j=0;j<width;j++){sum+=data[start+j]*osc;osc*=rotation;}
          reference.Add(sum.Real*sum.Real+sum.Imaginary*sum.Imaginary);
        }
      }
      return Math.Max(1e-18,Median(reference.ToArray())/Math.Log(2));
    }

    public void ConfirmFt4Identity(long generation,long trackId,int axis,DateTime slotUtc)
    {
      if(carrierMode!=AfcSignalMode.FT4||carrierGeneration!=generation||
          trackId<=0||trackId!=ft4TrackId||axis!=ft4TrackedAxis||lastFt4SyncUtc==default)return;
      if(Math.Abs((ft4FrameUtc-slotUtc).TotalSeconds)<=1.25)ft4AxisConfirmed=ft4FrameConfirmed=true;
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
