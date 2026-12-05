using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private readonly record struct IndexedHarmonic(int Order,double Hz,double Weight);
    private sealed record MatchedSpeechFrame(DateTime Epoch,double Coordinate,VoicedFit Fit,IndexedHarmonic[] Lines);
    private readonly record struct RelativeHarmonicFit(double Delta,double Sigma,int Support,double Scatter);
    private MatchedSpeechFrame? lastMatchedSpeechFrame;

    // Experimental differential estimator. Use common harmonic orders and
    // fit the pitch-change slope as a nuisance parameter instead of
    // differencing two independent absolute lattice intercepts.
    private AfcObservation EstimateSsbMatched(Complex[] bb,DateTime utc,long generation,double coordinate)
    {
      const int count=3072;
      double rate=sampleRate/2.0;
      DateTime end=utc.AddSeconds(bb.Length/(2*rate));
      DateTime epoch=end.AddSeconds(-count/(2*rate));
      var invalid=new AfcObservation(AfcSignalMode.SSB,epoch,generation,0,9999,0,false,
        WindowSeconds:count/rate,WindowEndUtc:end);
      if(bb.Length<count)return invalid;
      var previous=lastMatchedSpeechFrame;
      var current=ExtractMatchedSpeechFrame(bb,epoch,coordinate);
      lastMatchedSpeechFrame=current;
      if(previous==null||current==null||current.Fit.Side!=previous.Fit.Side)return invalid;
      double elapsed=(current.Epoch-previous.Epoch).TotalSeconds;
      if(elapsed<.05||elapsed>.6)return invalid;
      // The measured receiver-coordinate change is an association prior,
      // not independent evidence of speech displacement.
      bool known=double.IsFinite(current.Coordinate)&&double.IsFinite(previous.Coordinate);
      double expected=known?current.Coordinate-previous.Coordinate:0;
      double span=known?10+30*elapsed:100;
      var options=new List<RelativeHarmonicFit>();
      for(int shift=-2;shift<=2;shift++)
      {
        var fit=FitCommonHarmonics(previous,current,shift);
        if(fit is { } v&&Math.Abs(v.Delta-expected)<=span)options.Add(v);
      }
      if(options.Count==0)return invalid;
      var best=options.OrderByDescending(x=>x.Support).ThenBy(x=>x.Sigma).First();
      if(options.Any(x=>x.Support>=best.Support-1&&Math.Abs(x.Delta-best.Delta)>10&&
          x.Scatter<=best.Scatter+4))return invalid with { Ambiguous=true };
      return invalid with { IfOffsetHz=best.Delta,SigmaHz=best.Sigma,Confidence=.72,
        HasRelativeReference=true,RelativeReferenceUtc=previous.Epoch };
    }

    private MatchedSpeechFrame? ExtractMatchedSpeechFrame(Complex[] bb,DateTime epoch,double coordinate)
    {
      const int count=3072,fft=8192;
      double rate=sampleRate/2.0,bin=rate/fft;
      var spec=new Complex[fft];
      for(int i=0;i<count;i++)
        spec[i]=bb[bb.Length-count+i]*(.5-.5*Math.Cos(2*Math.PI*i/(count-1)));
      Fourier(spec);
      var noise=Enumerable.Range(-1000,2001).Select(k=>Power(spec,k)).ToArray();
      // A deterministic Hann sidelobe is not another harmonic. Keep a
      // relative spectral dynamic-range floor even in noiseless replay.
      double floor=Math.Max(Math.Max(1e-18,Median(noise)/Math.Log(2)),noise.Max()*1e-4);
      var lines=ExtractSpeechLines(spec,bin,floor);
      int side=lines.Where(x=>x.Hz>0).Sum(x=>x.Weight)>=lines.Where(x=>x.Hz<0).Sum(x=>x.Weight)?1:-1;
      var lane=lines.Where(x=>side*x.Hz>0).OrderByDescending(x=>Power(spec,(int)Math.Round(x.Hz/bin))).Take(14).ToArray();
      if(FitHarmonics(lane,side,true) is not { } fit)return null;
      var indexed=lane.Select(x=>new IndexedHarmonic((int)Math.Round((x.Hz-fit.Offset)/fit.Pitch),x.Hz,x.Weight))
        .Where(x=>Math.Abs(x.Hz-fit.Offset-x.Order*fit.Pitch)<=12)
        .GroupBy(x=>x.Order).Select(g=>g.OrderByDescending(x=>x.Weight).First()).ToArray();
      return indexed.Length>=5?new(epoch,coordinate,fit,indexed):null;
    }

    private static HarmonicLine[] ExtractSpeechLines(Complex[] spec,double bin,double floor)
    {
      var lines=new List<HarmonicLine>();
      int lo=(int)Math.Ceiling(250/bin),hi=(int)Math.Floor(2800/bin);
      for(int k=-hi;k<=hi;k++)
      {
        if(Math.Abs(k)<lo)continue;
        double v=Power(spec,k),a=Power(spec,k-1),b=Power(spec,k+1);
        if(v<10*floor||v<a||v<b)continue;
        double y0=Math.Log(Math.Max(a,1e-18)),y1=Math.Log(v),y2=Math.Log(Math.Max(b,1e-18));
        double d=y0-2*y1+y2;
        double frac=d< -1e-9?Math.Clamp(.5*(y0-y2)/d,-.5,.5):0;
        lines.Add(new((k+frac)*bin,Math.Min(4,Math.Log(v/floor))));
      }
      return lines.ToArray();
    }

    private static RelativeHarmonicFit? FitCommonHarmonics(MatchedSpeechFrame a,MatchedSpeechFrame b,int shift)
    {
      var pairs=(from x in a.Lines
        join y in b.Lines on x.Order+shift equals y.Order
        select (Order:(double)x.Order,Delta:y.Hz-x.Hz,Weight:Math.Min(x.Weight,y.Weight))).ToArray();
      if(pairs.Length<5)return null;
      double w=pairs.Sum(x=>x.Weight);
      double order=pairs.Sum(x=>x.Weight*x.Order)/w;
      double delta=pairs.Sum(x=>x.Weight*x.Delta)/w;
      double spread=pairs.Sum(x=>x.Weight*Math.Pow(x.Order-order,2));
      if(spread<10)return null;
      double slope=pairs.Sum(x=>x.Weight*(x.Order-order)*(x.Delta-delta))/spread;
      if(Math.Abs(slope-(b.Fit.Pitch-a.Fit.Pitch))>3)return null;
      double intercept=delta-order*slope;
      double variance=pairs.Sum(x=>x.Weight*Math.Pow(x.Delta-intercept-x.Order*slope,2))/w;
      double sigma=Math.Max(3,Math.Sqrt(variance*(1+order*order*w/spread)/Math.Max(1,pairs.Length-2)+
        a.Fit.Sigma*a.Fit.Sigma+b.Fit.Sigma*b.Fit.Sigma));
      return variance<=36&&sigma<=15?new(intercept,sigma,pairs.Length,Math.Sqrt(variance)):null;
    }
  }
}
