using System;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private readonly record struct BurstRequest(AfcSignalMode Mode,DateTime Center,long Generation,
      double Target,bool Pilot,long? EndSample,double Prediction,double Coordinate,AfcTrackingHintTimeline? Timeline);
    private long burstGeneration=long.MinValue;
    private AfcSignalMode burstMode;
    private bool burstPilot;
    private DateTime lastSteadyBurstUtc,previousSpeechUtc;
    private VoicedFit? previousBurstSpeech;
    private double previousSpeechCoordinate;
    private bool fastBurstSeen;
    private DateTime lastFastPresence,lastFastAbsence;

    private AfcObservation AnalyzeBurst(ReadOnlySpan<float> pcm,BurstRequest request)
    {
      DateTime end=request.Center.AddSeconds(pcm.Length/(2.0*sampleRate));
      if(burstGeneration!=request.Generation||burstMode!=request.Mode||burstPilot!=request.Pilot)
      {
        burstGeneration=request.Generation;burstMode=request.Mode;burstPilot=request.Pilot;
        lastSteadyBurstUtc=previousSpeechUtc=lastFastPresence=lastFastAbsence=default;
        previousBurstSpeech=null;fastBurstSeen=false;
      }
      var steady=AfcTrackingProfile.For(request.Mode,request.Pilot,AfcAcquisitionPreset.Adaptive);
      // Interleave the existing confirmation estimator with a short lane.
      // Do not count the same overlapping fast FFT as an extra CAT vote.
      if(fastBurstSeen&&pcm.Length>=steady.MinimumSamples&&
          (lastSteadyBurstUtc==default||(end-lastSteadyBurstUtc).TotalMilliseconds>=steady.CadenceMilliseconds))
      {
        lastSteadyBurstUtc=end;
        var confirmed=Analyze(pcm,request.Mode,request.Center,request.Generation,request.Target,request.Pilot,
          AfcAcquisitionPreset.Adaptive,endSample:request.EndSample,predictedIfHz:request.Prediction,
          receiverCoordinateHz:request.Coordinate,trackingTimeline:request.Timeline);
        // A recently observed transmission followed by a sustained absence
        // cannot be newly acquired solely from its old, long-window energy.
        double gap=request.Mode==AfcSignalMode.CW?200:150;
        if(lastFastPresence!=default&&lastFastAbsence>lastFastPresence&&
          lastFastPresence>=confirmed.SampleUtc.AddSeconds(-Math.Max(0,confirmed.WindowSeconds)*.5)&&
          (end-lastFastPresence).TotalMilliseconds>=gap)
          confirmed=confirmed with { HasAbsoluteReference=false,HasRelativeReference=false };
        return confirmed with { WindowEndUtc=end };
      }
      fastBurstSeen=true;
      int count=Math.Min(pcm.Length,(int)Math.Round(sampleRate*.18));
      var tail=pcm.Slice(pcm.Length-count);
      var bb=request.EndSample is long index?burstDdc.ReadWindow(tail,index,request.Generation):Downconvert(tail);
      double target=double.IsFinite(request.Prediction)?request.Prediction:
        double.IsFinite(request.Target)?request.Target:0;
      var result=request.Mode switch
      {
        AfcSignalMode.FM=>BurstFm(bb,end,request,target),
        AfcSignalMode.CW=>BurstTone(bb,end,request,target),
        AfcSignalMode.SSB when request.Pilot=>BurstTone(bb,end,request,target),
        _=>BurstSpeech(bb,end,request)
      };
      if(result.BurstKind==AfcBurstKind.NoSignal)lastFastAbsence=end;
      else lastFastPresence=end;
      return result;
    }

    private AfcObservation BurstEmpty(BurstRequest req,DateTime end,int count,AfcBurstKind kind=AfcBurstKind.NoSignal)
    {
      double seconds=count/(sampleRate*.5);
      return new(req.Mode,end.AddSeconds(-seconds*.5),req.Generation,0,9999,0,false,
        WindowSeconds:seconds,WindowEndUtc:end,BurstKind:kind);
    }

    private AfcObservation BurstTone(Complex[] bb,DateTime end,BurstRequest req,double target)
    {
      double rate=sampleRate*.5;
      var best=BurstEmpty(req,end,Math.Min(bb.Length,1024));
      foreach(int count in new[]{1024,2048,4096})
      {
        if(bb.Length<count)break;
        var center=end.AddSeconds(-count/(2*rate));
        var h=req.Timeline?.At(center);
        double lane=h is { } hint&&double.IsFinite(hint.PredictedIfHz)?hint.PredictedIfHz:target;
        var candidate=EstimateCwCandidate(bb,count,center,req.Generation,lane,55);
        if(candidate.Ambiguous)return best with { Ambiguous=true,BurstKind=AfcBurstKind.Presence };
        if(!candidate.HasAbsoluteReference)continue;
        // Same CFAR and local competing-peak checks as production CW.
        if(candidate.Confidence>=.8&&candidate.SigmaHz<=12)
          return candidate with { Mode=req.Mode,HasAbsoluteReference=false,WindowEndUtc=end,
            BurstKind=AfcBurstKind.AbsoluteCandidate };
        best=best with { BurstKind=AfcBurstKind.Presence };
      }
      if(bb.Length>=4096)
      {
        var keyed=EstimateKeyedCw(bb,end.AddSeconds(-bb.Length/(2*rate)),req.Generation,target,55,1024);
        if(keyed.Ambiguous)return best with { Ambiguous=true,BurstKind=AfcBurstKind.Presence };
        if(keyed.HasAbsoluteReference&&keyed.SigmaHz<=12)
          return keyed with { Mode=req.Mode,HasAbsoluteReference=false,WindowEndUtc=end,
            BurstKind=AfcBurstKind.AbsoluteCandidate };
      }
      return best;
    }

    private AfcObservation BurstFm(Complex[] bb,DateTime end,BurstRequest req,double target)
    {
      int n=bb.Length>=2048?2048:bb.Length>=1024?1024:0;
      var empty=BurstEmpty(req,end,n);
      if(n==0||Math.Abs(target)>6800)return empty;
      double rate=sampleRate*.5,bin=rate/n;
      var lane=bb.AsSpan(bb.Length-n,n).ToArray();
      var spectrum=new Complex[n];
      for(int i=0;i<n;i++)spectrum[i]=lane[i]*(.5-.5*Math.Cos(Math.Tau*i/(n-1)));
      Fourier(spectrum);
      double bandwidth=SelectFmHalfBandwidth(spectrum,bin,target);
      var center=end.AddSeconds(-n/(2*rate));
      var estimate=EstimateFmBand(lane,center,req.Generation,target,(bandwidth,spectrum,bin),out bool usable);
      if(!usable)return empty;
      var symmetry=FitFmSymmetry(k=>Power(spectrum,k),bin,target,bandwidth,Math.Log(2),750);
      bool present=estimate.Confidence>=.22||symmetry.HasValue;
      if(!present)return empty;
      if(!estimate.HasAbsoluteReference||estimate.Confidence<.6||estimate.SigmaHz>100||
         symmetry is not { } fit||Math.Abs(estimate.IfOffsetHz-fit.Offset)>100)
        return empty with { BurstKind=AfcBurstKind.Presence };
      return estimate with { HasAbsoluteReference=false,WindowSeconds=n/rate,WindowEndUtc=end,
        SigmaHz=Math.Max(estimate.SigmaHz,Math.Abs(estimate.IfOffsetHz-fit.Offset)),
        BurstKind=AfcBurstKind.AbsoluteCandidate };
    }

    private AfcObservation BurstSpeech(Complex[] bb,DateTime end,BurstRequest req)
    {
      int count=Math.Min(3072,bb.Length);
      var empty=BurstEmpty(req,end,count);
      if(count<1024)return empty;
      const int fft=8192;
      var spectrum=new Complex[fft];
      for(int i=0;i<count;i++)spectrum[i]=bb[bb.Length-count+i]*(.5-.5*Math.Cos(Math.Tau*i/(count-1)));
      Fourier(spectrum);
      double bin=sampleRate*.5/fft;
      var noise=Enumerable.Range(-400,801).Select(k=>Power(spectrum,k)).ToArray();
      double floor=Math.Max(1e-18,Median(noise)/Math.Log(2));
      var lines=ExtractSpeechLines(spectrum,bin,floor);
      int lo=(int)Math.Ceiling(250/bin),hi=(int)Math.Floor(2800/bin);
      double positive=0,negative=0;
      for(int k=lo;k<=hi;k++){positive+=Power(spectrum,k);negative+=Power(spectrum,-k);}
      bool activity=Math.Max(positive,negative)>2.5*Math.Max(floor*(hi-lo+1),Math.Min(positive,negative));
      if(!activity){previousBurstSpeech=null;return empty;}
      var present=empty with { BurstKind=AfcBurstKind.Presence };
      if(count<3072)return present;
      int side=lines.Where(x=>x.Hz>0).Sum(x=>x.Weight)>=lines.Where(x=>x.Hz<0).Sum(x=>x.Weight)?1:-1;
      var fit=FitHarmonics(lines.Where(x=>Math.Sign(x.Hz)==side).OrderByDescending(x=>x.Weight).Take(18).ToArray(),side,true);
      var hint=req.Timeline?.At(present.SampleUtc);
      return BurstSpeechLink(fit,present,hint?.ReceiverCoordinateHz??req.Coordinate);
    }

    private AfcObservation BurstSpeechLink(VoicedFit? fit,AfcObservation obs,double coordinate)
    {
      var prior=previousBurstSpeech;
      DateTime priorUtc=previousSpeechUtc;
      double priorCoordinate=previousSpeechCoordinate;
      previousBurstSpeech=fit;previousSpeechUtc=obs.SampleUtc;previousSpeechCoordinate=coordinate;
      if(fit is not { } current)return obs;
      var stat=obs with { BurstKind=AfcBurstKind.StatisticalCandidate,
        StatisticalOffsetHz=current.Offset,StatisticalSigmaHz=current.Sigma,Confidence=.65 };
      if(prior is not { } old||old.Side!=current.Side||
         (obs.SampleUtc-priorUtc).TotalSeconds is <=0 or >.30||
         !double.IsFinite(coordinate)||!double.IsFinite(priorCoordinate)||
         Math.Abs(current.Pitch-old.Pitch)>Math.Max(3,.04*old.Pitch))return stat;
      double coordinateStep=coordinate-priorCoordinate;
      double shift=coordinateStep+Math.IEEERemainder(current.Offset-old.Offset-coordinateStep,current.Pitch);
      double sigma=Math.Sqrt(old.Sigma*old.Sigma+current.Sigma*current.Sigma);
      if(Math.Abs(shift-coordinateStep)>.25*current.Pitch||sigma>15)return stat;
      // Relative only: neither the first nor the linked frame establishes
      // an absolute suppressed-carrier frequency.
      return stat with { BurstKind=AfcBurstKind.RelativeCandidate,IfOffsetHz=shift,
        SigmaHz=sigma,Confidence=.8,RelativeReferenceUtc=priorUtc };
    }
  }
}
