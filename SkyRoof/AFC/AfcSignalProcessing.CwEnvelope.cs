using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  // Time-aligned matched-tone power profile, derived from the same
  // narrowband phasor/continuity evidence used by the CW Skimmer. No
  // hard WPM or Morse character requirement, and no absolute amplitude
  // comparison between radio gain settings.
  public sealed record AfcCwEnvelope(DateTime FirstUtc,double HopSeconds,double[] LogPower)
  {
    public double SupportSeconds=>(LogPower.Length+1)*HopSeconds;
    public DateTime CenterUtc=>FirstUtc.AddSeconds((LogPower.Length-1)*HopSeconds*.5);
    public static AfcCwEnvelope? Measure(Complex[] samples,double rate,DateTime end,double hz)
    {
      int hop=(int)Math.Round(rate*.02),window=2*hop;
      int frames=Math.Min(28,(samples.Length-window)/hop+1);
      if(frames<8)return null;
      int start=samples.Length-window-(frames-1)*hop;
      var power=new double[frames];
      var step=Complex.FromPolarCoordinates(1,-Math.Tau*hz/rate);
      for(int f=0;f<frames;f++)
      {
        Complex sum=Complex.Zero,p=Complex.One;
        for(int k=0;k<window;k++)
        {
          sum+=samples[start+f*hop+k]*p*(.5-.5*Math.Cos(Math.Tau*k/(window-1)));
          p*=step;
        }
        power[f]=Math.Log(1e-18+sum.Magnitude*sum.Magnitude);
      }
      return new(end.AddSeconds((start+window*.5-samples.Length)/rate),hop/rate,power);
    }
    public double Distance(AfcCwEnvelope? other)
    {
      if(other is null||Math.Abs(HopSeconds-other.HopSeconds)>1e-6)return 0;
      double shift=(FirstUtc-other.FirstUtc).TotalSeconds/HopSeconds;
      int lo=Math.Max(0,(int)Math.Ceiling(-shift));
      int hi=Math.Min(LogPower.Length,(int)Math.Floor(other.LogPower.Length-1-shift)+1);
      int n=hi-lo;
      if(n<8)return 0;
      double OtherAt(int i)
      {
        double x=i+shift;
        int j=(int)Math.Floor(x);
        double fraction=x-j;
        return other.LogPower[j]*(1-fraction)+other.LogPower[Math.Min(j+1,other.LogPower.Length-1)]*fraction;
      }
      double a=0,b=0;
      for(int i=lo;i<hi;i++){a+=LogPower[i];b+=OtherAt(i);}
      a/=n;b/=n;
      double aa=0,bb=0,ab=0;
      for(int i=lo;i<hi;i++)
      {
        double x=LogPower[i]-a,y=OtherAt(i)-b;
        aa+=x*x;bb+=y*y;ab+=x*y;
      }
      // No keying evidence for a constant-envelope window.
      if(aa/n<.2||bb/n<.2)return 0;
      return Math.Clamp(2*(1-ab/Math.Sqrt(aa*bb)),0,4);
    }
  }
}
