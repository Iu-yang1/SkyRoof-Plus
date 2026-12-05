using System;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.AFC
{
  public static class AfcMeasurementCodec
  {
    private static long Ms(DateTime utc)=>utc==default?0:new DateTimeOffset(utc).ToUnixTimeMilliseconds();
    private static DateTime Utc(long ms)=>ms==0?default:DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
    public static AfcMeasurement Encode(AfcObservation obs)
    {
      var result=new AfcMeasurement
      {
        SampleUtcMilliseconds=Ms(obs.SampleUtc),Generation=obs.Generation,
        IfOffsetHz=obs.IfOffsetHz,SigmaHz=obs.SigmaHz,Confidence=obs.Confidence,
        AbsoluteReference=obs.HasAbsoluteReference,Ambiguous=obs.Ambiguous,
        WindowSeconds=obs.WindowSeconds,WindowEndUtcMilliseconds=Ms(obs.WindowEndUtc),
        RelativeReference=obs.HasRelativeReference,RelativeReferenceUtcMilliseconds=Ms(obs.RelativeReferenceUtc),
        TargetTrackId=obs.TargetTrackId,BurstKind=(int)obs.BurstKind
      };
      if(double.IsFinite(obs.StatisticalOffsetHz))result.StatisticalOffsetHz=obs.StatisticalOffsetHz;
      if(double.IsFinite(obs.StatisticalSigmaHz))result.StatisticalSigmaHz=obs.StatisticalSigmaHz;
      return result;
    }

    public static AfcObservation Decode(AfcSignalMode mode,AfcMeasurement value) =>
      new(mode,Utc(value.SampleUtcMilliseconds),value.Generation,value.IfOffsetHz,value.SigmaHz,
        value.Confidence,value.AbsoluteReference,value.Ambiguous,WindowSeconds:value.WindowSeconds,
        WindowEndUtc:Utc(value.WindowEndUtcMilliseconds),HasRelativeReference:value.RelativeReference,
        StatisticalOffsetHz:value.HasStatisticalOffsetHz?value.StatisticalOffsetHz:double.NaN,
        StatisticalSigmaHz:value.HasStatisticalSigmaHz?value.StatisticalSigmaHz:double.NaN,
        RelativeReferenceUtc:Utc(value.RelativeReferenceUtcMilliseconds),
        TargetTrackId:value.TargetTrackId,BurstKind:Enum.IsDefined((AfcBurstKind)value.BurstKind)?(AfcBurstKind)value.BurstKind:AfcBurstKind.NoSignal);
  }
}
