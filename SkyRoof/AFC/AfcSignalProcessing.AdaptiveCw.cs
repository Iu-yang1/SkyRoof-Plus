using System;
using System.Numerics;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private DateTime lastAdaptiveCwUtc;
    private readonly AfcToneTrackBank toneTracks = new();

    private AfcObservation EstimateAdaptiveCw(Complex[] bb, DateTime utc,
      long generation, double expectedHz, bool hasRfPrediction,double receiverCoordinateHz,
      AfcTrackingHintTimeline? trackingTimeline)
    {
      double rate = sampleRate / 2.0;
      DateTime endUtc=utc.AddSeconds(bb.Length/(2*rate));
      double SearchAt(DateTime center)
      {
        var h=trackingTimeline?.At(center);
        return h.HasValue&&double.IsFinite(h.Value.PredictedIfHz)?h.Value.PredictedIfHz:expectedHz;
      }
      double? AtEnd(AfcObservation o)
      {
        if(trackingTimeline!=null&&trackingTimeline.TryTranslate(o.SampleUtc,o.WindowSeconds,o.SigmaHz,
          endUtc,receiverCoordinateHz,out double? shift))
          return shift.HasValue?o.IfOffsetHz+shift.Value:null;
        return o.IfOffsetHz;
      }
      bool Same(AfcObservation a,AfcObservation b,double tolerance)
        => AtEnd(a) is double x&&AtEnd(b) is double y&&Math.Abs(x-y)<=tolerance;
      DateTime recentCenter = utc.AddSeconds(Math.Max(0, bb.Length - 1024) / (2 * rate));
      AfcObservation best = new(AfcSignalMode.CW, recentCenter, generation, 0, 9999, 0, false);
      // 43/85/171/341/683 ms at the nominal 24 kHz complex sample rate.
      // A short reliable hypothesis takes precedence over inconsistent old energy.
      for (int count = 1024; count <= 16384 && count <= bb.Length; count *= 2)
      {
        var center = utc.AddSeconds((bb.Length - count) / (2 * rate));
        if (center <= lastAdaptiveCwUtc) continue;
        var candidate = EstimateCwCandidate(bb, count, center, generation, SearchAt(center),
          hasRfPrediction ? toneTracks.SearchHalfWidth(utc.AddSeconds(bb.Length/(2*rate))) : 55);
        if (!candidate.HasAbsoluteReference || !AtEnd(candidate).HasValue) continue;
        if (!best.HasAbsoluteReference ||
            (Same(best,candidate,Math.Max(8,3*best.SigmaHz)) &&
            candidate.SigmaHz < best.SigmaHz && candidate.Confidence >= best.Confidence - .12))
          best = candidate;
      }
      // A phase-continuous keyed carrier can gain coherent energy over a
      // longer aperture. Only run this acquisition fallback when no short
      // window qualified; phase-discontinuous keying retains the noncoherent path.
      const int longCount=32768;
      if(!best.HasAbsoluteReference && bb.Length>=longCount)
      {
        DateTime center=utc.AddSeconds((bb.Length-longCount)/(2*rate));
        if(center>lastAdaptiveCwUtc)
          best=EstimateCwCandidate(bb,longCount,center,generation,SearchAt(center),
            hasRfPrediction?toneTracks.SearchHalfWidth(endUtc):55);
      }
      if(best.HasAbsoluteReference&&!AtEnd(best).HasValue)best=best with { HasAbsoluteReference=false };
      if (!best.HasAbsoluteReference && bb.Length>=8192)
        best=EstimateKeyedCw(bb,utc,generation,expectedHz,hasRfPrediction?toneTracks.SearchHalfWidth(endUtc):55);
      if(best.HasAbsoluteReference&&!AtEnd(best).HasValue)best=best with { HasAbsoluteReference=false };
      var candidates = DetectToneTracks(bb, utc, generation, expectedHz);
      if (best.HasAbsoluteReference)
      {
        candidates.RemoveAll(x => Same(x,best,Math.Max(6,3*best.SigmaHz)));
        candidates.Insert(0,best);
      }
      if(cwEnvelopeAssociation)
      {
        for(int i=0;i<candidates.Count;i++)
        {
          var candidate=candidates[i];
          if(candidate.HasAbsoluteReference)
            candidates[i]=candidate with { Envelope=AfcCwEnvelope.Measure(bb,rate,endUtc,candidate.IfOffsetHz) };
        }
      }
      var associated = toneTracks.Update(endUtc, expectedHz, hasRfPrediction, candidates,receiverCoordinateHz,trackingTimeline);
      // Wide FFT candidates maintain track identity, but only a local
      // qualified CW measurement may drive the RF control estimator.
      if (associated is { } selected && best.HasAbsoluteReference &&
          Same(selected,best,Math.Max(4,2*best.SigmaHz)) &&
          best.SampleUtc > lastAdaptiveCwUtc)
      {
        lastAdaptiveCwUtc = best.SampleUtc;
        return best with { SigmaHz=Math.Max(best.SigmaHz,selected.SigmaHz), WindowEndUtc = endUtc, TargetTrackId=toneTracks.SelectedId ?? 0 };
      }
      return new(AfcSignalMode.CW, recentCenter, generation, 0, 9999, 0, false,
        Ambiguous: toneTracks.SelectedAmbiguous, WindowEndUtc: endUtc);
    }

    private List<AfcObservation> DetectToneTracks(Complex[] bb, DateTime utc,
      long generation, double hint)
    {
      var output = new List<AfcObservation>();
      int count=bb.Length>=4096?4096:bb.Length>=2048?2048:0;
      if(count==0) return output;
      int nfft=count*4;
      double rate=sampleRate/2.0,bin=rate/nfft;
      var spec=new Complex[nfft];
      for(int i=0;i<count;i++)
        spec[i]=bb[bb.Length-count+i]*(.5-.5*Math.Cos(2*Math.PI*i/(count-1)));
      Fourier(spec);
      int lo=(int)Math.Ceiling(Math.Max(-8000,hint-3000)/bin);
      int hi=(int)Math.Floor(Math.Min(8000,hint+3000)/bin);
      if(hi<=lo) return output;
      double[] noise=Enumerable.Range(lo,hi-lo+1).Where(i=>(i-lo)%4==0).Select(i=>Power(spec,i)).ToArray();
      double floor=Math.Max(1e-18,Median(noise)/Math.Log(2));
      var peaks=new List<(int Bin,double Power)>();
      for(int b=lo;b<=hi;b++)
      {
        double p=Power(spec,b);
        if(p>=14*floor && p>=Power(spec,b-1) && p>=Power(spec,b+1)) peaks.Add((b,p));
      }
      double maximum=peaks.Count==0?0:peaks.Max(p=>p.Power);
      DateTime center=utc.AddSeconds((bb.Length-count)/(2*rate));
      foreach(var peak in peaks.OrderByDescending(p=>p.Power))
      {
        if(peak.Power<maximum*.0001) continue;
        double y0=Math.Log(Math.Max(1e-18,Power(spec,peak.Bin-1)));
        double y1=Math.Log(Math.Max(1e-18,peak.Power));
        double y2=Math.Log(Math.Max(1e-18,Power(spec,peak.Bin+1)));
        double curvature=y0-2*y1+y2;
        double frac=curvature< -1e-9?Math.Clamp(.5*(y0-y2)/curvature,-.5,.5):0;
        double hz=(peak.Bin+frac)*bin, ratio=peak.Power/floor;
        if(output.Any(o=>Math.Abs(o.IfOffsetHz-hz)<2*rate/count)) continue;
        double confidence=Math.Clamp((10*Math.Log10(ratio)-3)/14,0,1);
        output.Add(new(AfcSignalMode.CW,center,generation,hz,
          Math.Max(.5,rate/count/Math.Sqrt(ratio)),confidence,confidence>=.6,
          WindowSeconds:count/rate));
        if(output.Count>=16) break;
      }
      return output;
    }

    private AfcObservation EstimateCwCandidate(Complex[] bb, int count, DateTime utc,
      long generation, double expectedHz, double halfWidth)
    {
      int nfft = count * 4;
      double rate = sampleRate / 2.0, bin = rate / nfft;
      var spec = new Complex[nfft];
      var window = new Complex[count];
      for (int i = 0; i < count; i++)
      {
        window[i] = bb[bb.Length - count + i] * (.5 - .5 * Math.Cos(2 * Math.PI * i / (count - 1)));
        spec[i] = window[i];
      }
      Fourier(spec);
      // Preserve the explicit operator-selected lane; multi-target wide search is P1.
      int lo = (int)Math.Ceiling((expectedHz - halfWidth) / bin);
      int hi = (int)Math.Floor((expectedHz + halfWidth) / bin);
      double peak = 0;
      int k = 0;
      for (int b = lo; b <= hi; b++)
      {
        double v = Power(spec, b);
        if (v > peak && v >= Power(spec, b - 1) && v >= Power(spec, b + 1))
        { peak = v; k = b; }
      }
      var invalid = new AfcObservation(AfcSignalMode.CW, utc, generation, 0, 9999, 0, false);
      if (peak <= 1e-18) return invalid;
      // A distant strong tone can create deterministic Hann sidelobes even
      // without receiver noise. Reject a candidate below -40 dBc of the
      // strongest peak in the usable IF, pending the multi-track estimator.
      double maximum = peak;
      int usable = Math.Min(nfft / 2 - 1, (int)(8000 / bin));
      for (int b = -usable; b <= usable; b++)
        maximum = Math.Max(maximum, Power(spec, b));
      if (peak < maximum * .0001) return invalid;
      double[] noise = new double[96];
      for (int i = 0; i < 48; i++)
      {
        // Independent DFT spacing rather than treating zero padding as evidence.
        int delta = 12 + 4 * i;
        noise[i] = Power(spec, k - delta);
        noise[i + 48] = Power(spec, k + delta);
      }
      double ratio = peak / Math.Max(1e-18, Median(noise) / Math.Log(2));
      // CFAR search-volume penalty: the same per-bin false alarm rate
      // cannot be used unchanged when the covariance broadens the search.
      if (ratio < 14 + Math.Log(Math.Max(1,halfWidth/55))) return invalid;
      for (int b = lo; b <= hi; b++)
        if (Math.Abs(b-k) > 8 && Power(spec,b) > .4 * peak &&
            Power(spec,b) >= Power(spec,b-1) && Power(spec,b) >= Power(spec,b+1))
          return invalid with { Ambiguous = true };

      // Local continuous-frequency maximum of the windowed periodogram.
      double left = (k-1)*bin, right = (k+1)*bin;
      const double g = .6180339887498949;
      double a = right-g*(right-left), bHz = left+g*(right-left);
      double pa = TonePower(window,a,rate), pb = TonePower(window,bHz,rate);
      for (int j=0;j<10;j++)
      {
        if (pa < pb)
        { left=a; a=bHz; pa=pb; bHz=left+g*(right-left); pb=TonePower(window,bHz,rate); }
        else
        { right=bHz; bHz=a; pb=pa; a=right-g*(right-left); pa=TonePower(window,a,rate); }
      }
      double hz = (left+right)/2;
      if (Math.Abs(hz-expectedHz)>halfWidth) return invalid;
      double sigma = Math.Max(.25, rate/count/Math.Sqrt(ratio));
      double confidence = Math.Clamp((10*Math.Log10(ratio)-3)/14,0,1);
      return new(AfcSignalMode.CW, utc, generation, hz, sigma, confidence, confidence>=.6,
        WindowSeconds: count / rate);
    }

    private static double TonePower(Complex[] window, double hz, double rate)
    {
      Complex step = Complex.FromPolarCoordinates(1,-2*Math.PI*hz/rate);
      Complex phase = Complex.One, sum = Complex.Zero;
      foreach (Complex value in window) { sum += value*phase; phase *= step; }
      return sum.Real*sum.Real + sum.Imaginary*sum.Imaginary;
    }
  }
}
