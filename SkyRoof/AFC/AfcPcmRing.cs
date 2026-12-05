using System;

namespace SkyRoof.AFC
{
  public sealed class AfcPcmRing
  {
    private readonly float[] data;
    private int write;
    public int Used { get; private set; }
    public AfcPcmRing(int capacity=360000) => data=new float[capacity];

    public void Clear() => write=Used=0;

    public void Append(float value)
    {
      data[write]=float.IsFinite(value)?value:0;
      write=(write+1)%data.Length;
      Used=Math.Min(Used+1,data.Length);
    }

    public void Append(ReadOnlySpan<float> samples)
    {
      foreach(var value in samples) Append(value);
    }

    public float[] Copy(int tail,int count)
    {
      if(tail<0||count<0||tail+count>Used)
        throw new ArgumentOutOfRangeException(nameof(count),"Requested IF samples are not buffered.");
      var result=new float[count];
      int start=(write-tail-count+data.Length)%data.Length;
      int first=Math.Min(count,data.Length-start);
      Array.Copy(data,start,result,0,first);
      Array.Copy(data,0,result,first,count-first);
      return result;
    }

    public static bool FramesContinuous(long expectedStart,long actualStart)
      => expectedStart<0 || actualStart<0 || expectedStart==actualStart;

    public static DateTime NormalizePacketUtc(DateTime incoming,DateTime previousNormalized,
      DateTime previousSource,int samples,out bool discontinuity)
    {
      if(incoming.Kind!=DateTimeKind.Utc)
        incoming=incoming.Kind==DateTimeKind.Unspecified?
          DateTime.SpecifyKind(incoming,DateTimeKind.Utc):incoming.ToUniversalTime();
      discontinuity=false;
      if(previousNormalized==default) return incoming;
      double seconds=Math.Max(1,samples)/48000.0;
      DateTime next=previousNormalized.AddSeconds(seconds);
      // Coarse/duplicate packet stamps do not discard valid PCM. A forward
      // gap beyond packet duration or a true backwards jump does.
      if(previousSource!=default&&((previousSource-incoming).TotalSeconds>.25||
          (incoming-previousSource).TotalSeconds>seconds+.25))
      {
        discontinuity=true;
        return incoming;
      }
      return incoming>next?incoming:next;
    }
  }
}
