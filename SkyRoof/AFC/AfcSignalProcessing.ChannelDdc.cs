using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private static Complex[] MixChannel(Complex[] input,double center,double rate)
    {
      var shifted=new Complex[input.Length];
      Complex phase=Complex.One;
      Complex step=Complex.FromPolarCoordinates(1,-2*Math.PI*center/rate);
      int index=0;
      foreach(var sample in input)
      {
        shifted[index++]=sample*phase;
        phase*=step;
      }
      return shifted;
    }

    private static Complex[] FilterChannel(Complex[] input,double[] taps,int decimation=1)
    {
      if(input.Length<taps.Length)return Array.Empty<Complex>();
      var output=new Complex[(input.Length-taps.Length)/decimation+1];
      int offset=0;
      foreach(ref Complex result in output.AsSpan())
      {
        int index=offset;
        Complex sum=Complex.Zero;
        foreach(var tap in taps)sum+=input[index++]*tap;
        result=sum;
        offset+=decimation;
      }
      return output;
    }
  }
}
