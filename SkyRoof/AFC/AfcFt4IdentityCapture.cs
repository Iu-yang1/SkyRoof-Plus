using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using VE3NEA;

namespace SkyRoof.AFC
{
  public sealed record AfcFt4Identity(long Generation, DateTime SlotUtc,
    double IfHz, int Axis, string Message, long TrackId=0);

  public readonly record struct AfcReceiverMotion(DateTime Utc,double CoordinateHz);

  // One independent native decoder module; never serialize TX encoding or
  // the normal FT4 console decoder behind this optional RX AFC evidence.
  public sealed class AfcFt4IdentityCapture
  {
    private const long SlotTicks = 75_000_000;
    public const int SlotSamples = NativeFT4Coder.DECODE_SAMPLE_COUNT;
    private const int Rate = 48000;
    private static readonly object nativeDecodeSync = new();
    private readonly object sync = new();
    private AfcObservation? candidate;
    private readonly List<AfcReceiverMotion> motion=new();
    private long generation = -1, lastSlot = -1;
    private bool decoding;
    private AfcFt4Identity? latest;
    public string LastError { get; private set; } = "";

    public void Observe(AfcObservation observation)
    {
      if (observation.Mode != AfcSignalMode.FT4 || !observation.HasAbsoluteReference ||
          observation.Ambiguous || observation.Ft4FrameUtc == default ||
          observation.Ft4Axis is not (1 or -1)) return;
      lock (sync)
      {
        if(observation.Generation<generation)return;
        ResetGeneration(observation.Generation);
        if (candidate is not { } prior || observation.SampleUtc > prior.SampleUtc)
        {
          if(latest is { } old && old.TrackId!=observation.TargetTrackId) latest=null;
          candidate = observation;
        }
      }
    }

    private void ResetGeneration(long version)
    {
      if (version == generation) return;
      generation = version;
      candidate = null;
      motion.Clear();
      latest = null;
      lastSlot = -1;
      LastError = "";
    }

    public void RecordReceiverCoordinate(long version,DateTime utc,double coordinateHz)
    {
      if(utc.Kind!=DateTimeKind.Utc||!double.IsFinite(coordinateHz))return;
      lock(sync)
      {
        if(version<generation)return;
        ResetGeneration(version);
        if(motion.Count>0&&utc<=motion[^1].Utc)return;
        motion.Add(new(utc,coordinateHz));
        motion.RemoveAll(x=>(utc-x.Utc).TotalSeconds>20);
        if(motion.Count>512)motion.RemoveRange(0,motion.Count-512);
      }
    }

    // copyWindow takes the distance in samples from the current ring end
    // to the requested slot end, then the number of samples to copy.
    public void TrySchedule(long version, DateTime endUtc, int available,
      double ifReferenceHz, Func<int,int,float[]> copyWindow)
    {
      lock (sync)
      {
        if(version<generation)return;
        ResetGeneration(version);
        if (decoding || candidate is not { } obs) return;
        long slot = (obs.Ft4FrameUtc.Ticks + SlotTicks/2)/SlotTicks;
        if (slot <= lastSlot) return;
        DateTime utc = new(slot*SlotTicks,DateTimeKind.Utc);
        long tail = (long)Math.Round((endUtc-utc).TotalSeconds*Rate)-SlotSamples;
        if (tail < 0) return;
        if (tail+SlotSamples > available)
        {
          lastSlot=slot; // missing beginning; never zero-fill missing IF
          return;
        }
        var pcm=copyWindow((int)tail,SlotSamples);
        lastSlot=slot;
        decoding=true;
        _=DecodeAndPublishAsync(pcm,obs,utc,ifReferenceHz,motion.ToArray());
      }
    }

    public AfcFt4Identity? Latest(long version, DateTime now)
    {
      lock (sync)
      {
        if(version<generation)return null;
        ResetGeneration(version);
        return latest is { } value && now>=value.SlotUtc &&
          (now-value.SlotUtc).TotalSeconds<=15 ? value : null;
      }
    }

    private async Task DecodeAndPublishAsync(float[] pcm,AfcObservation obs,DateTime utc,double reference,AfcReceiverMotion[] receiverMotion)
    {
      AfcFt4Identity? result=null;
      string error="";
      try { result=await Task.Run(()=>Decode(pcm,obs,utc,reference,receiverMotion)).ConfigureAwait(false); }
      catch(Exception ex) { error=ex.Message; }
      lock(sync)
      {
        decoding=false;
        if(obs.Generation!=generation || candidate is not { } current ||
            current.TargetTrackId!=obs.TargetTrackId)return;
        latest=result;
        LastError=error;
      }
    }

    public static AfcFt4Identity? Decode(float[] pcm,AfcObservation obs,
      DateTime slotUtc,double ifReferenceHz=12000,IReadOnlyList<AfcReceiverMotion>? receiverMotion=null)
    {
      if(pcm.Length!=SlotSamples||obs.Ft4Axis is not (1 or -1))
        throw new ArgumentException("FT4 identity requires one complete IF slot and its axis.");
      MixSlot(pcm,obs,slotUtc,ifReferenceHz,receiverMotion);
      var messages=new List<string>();
      var stage=NativeFT4Coder.QsoStage.CALLING;
      int center=1500, upper=3000;
      var empty=new byte[NativeFT4Coder.MAX_CALL_LENGTH+1];
      NativeFT4Coder.DecodedMessageCallback callback=ptr=>
      {
        if(Marshal.PtrToStringAnsi(ptr) is { } raw) messages.Add(raw);
      };
      lock (nativeDecodeSync)
        DecodeNative(pcm,ref stage,ref center,ref upper,empty,empty,callback);
      GC.KeepAlive(callback);
      return Match(messages,obs,slotUtc);
    }

    private static void MixSlot(float[] pcm,AfcObservation obs,DateTime slotUtc,
      double ifReferenceHz,IReadOnlyList<AfcReceiverMotion>? motion)
    {
      double mixer=ifReferenceHz+obs.IfOffsetHz-obs.Ft4Axis*1500;
      var points=motion?.Where(x=>double.IsFinite(x.CoordinateHz)).OrderBy(x=>x.Utc).ToArray()
        ?? Array.Empty<AfcReceiverMotion>();
      // Only reconstruct motion if the measured group has a historical
      // receiver coordinate. Never infer a CAT step from a requested write.
      int referenceIndex=Array.FindLastIndex(points,x=>x.Utc<=obs.SampleUtc);
      double reference=referenceIndex>=0?points[referenceIndex].CoordinateHz:0;
      int index=Array.FindLastIndex(points,x=>x.Utc<=slotUtc);
      double phase=0;
      for(int i=0;i<pcm.Length;i++)
      {
        long ticks=slotUtc.Ticks+(long)i*TimeSpan.TicksPerSecond/Rate;
        while(index+1<points.Length&&points[index+1].Utc.Ticks<=ticks)index++;
        double delta=referenceIndex>=0&&index>=0?points[index].CoordinateHz-reference:0;
        pcm[i]*=(float)Math.Cos(phase);
        phase+=2*Math.PI*(mixer+delta)/Rate;
        if(phase>2*Math.PI||phase< -2*Math.PI)phase%=2*Math.PI;
      }
    }

    public static AfcFt4Identity? Match(IEnumerable<string> messages,
      AfcObservation obs,DateTime slotUtc)
    {
      if(obs.Ft4FrameUtc!=default && Math.Abs((obs.Ft4FrameUtc-slotUtc).TotalSeconds)>1.25)
        return null;
      var matches=new HashSet<string>(StringComparer.Ordinal);
      foreach(var raw in messages)
      {
        if(raw.Length<25||!double.TryParse(raw.AsSpan(16,4),NumberStyles.Float,
            CultureInfo.InvariantCulture,out double af)||Math.Abs(af-1500)>12) continue;
        string body=raw.Substring(24,Math.Min(35,raw.Length-24)).Trim();
        if(body.Length==0||body.Contains('?')||(raw.Length>60&&raw[60]=='?')) continue;
        matches.Add(body);
      }
      // No association when different decoded messages share the lane.
      return matches.Count==1 ? new(obs.Generation,slotUtc,obs.IfOffsetHz,
        obs.Ft4Axis,matches.Single(),obs.TargetTrackId) : null;
    }

    [DllImport("ft4_afc_coder",EntryPoint="decode_ft4",
      CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
    private static extern void DecodeNative([In] float[] samples,
      ref NativeFT4Coder.QsoStage stage,ref int center,ref int upper,
      [In] byte[] myCall,[In] byte[] hisCall,NativeFT4Coder.DecodedMessageCallback callback);
  }
}
