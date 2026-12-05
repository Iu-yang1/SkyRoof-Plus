using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SkyRoof.AFC
{
  public readonly record struct AfcCapturedPcm(float[] Samples,DateTime EndUtc,
    long FirstSampleIndex,bool Discontinuity,bool HardwareTimestamp);

  // GetBuffer QPC is in 100 ns units at the first frame. Use a monotonic
  // clock anchor, not the callback delivery time.
  public sealed class AfcSampleClock
  {
    private readonly long anchorQpc;
    private readonly DateTime anchorUtc;
    private long next=-1;
    private DateTime previousEnd;
    private bool previousTrusted;
    public AfcSampleClock(long qpc100ns,DateTime utc)
    { anchorQpc=qpc100ns;anchorUtc=utc; }
    public (DateTime EndUtc,bool Discontinuity,bool HardwareTimestamp) Map(
      long position,long qpc100ns,int count,int rate,bool gap,bool timestampError,DateTime arrival)
    {
      double duration=count/(double)rate;
      bool trusted=!timestampError && qpc100ns>0 && position>=0;
      DateTime end=trusted?anchorUtc.AddTicks(qpc100ns-anchorQpc).AddSeconds(duration)
        : previousEnd!=default&&!gap?previousEnd.AddSeconds(duration):arrival;
      bool discontinuity=gap || (trusted&&next>=0&&position!=next) ||
        (previousEnd!=default&&trusted!=previousTrusted);
      if(trusted&&previousEnd!=default&&Math.Abs((end-previousEnd).TotalSeconds-duration)>.025)
        discontinuity=true;
      previousEnd=end;previousTrusted=trusted;next=trusted?position+count:-1;
      return (end,discontinuity,trusted);
    }
  }

  // NAudio 2.3.0 exposes the four-output GetBuffer. Keep all COM operations
  // on the same worker; non-native-rate endpoints use the legacy resampler.
  public sealed class AfcHardwareIfCapture : IDisposable
  {
    private readonly CancellationTokenSource stop=new();
    private readonly Task worker;
    private readonly TaskCompletionSource<bool> started=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsRunning=>started.Task.IsCompletedSuccessfully&&started.Task.Result&&!worker.IsCompleted;
    public string DeviceName { get; private set; }="48 kHz WASAPI IF";
    private AfcHardwareIfCapture(string endpoint,bool loopback,int channel,
      Action<AfcCapturedPcm> receive,Action<Exception> failed)
    { worker=Task.Run(()=>Run(endpoint,loopback,channel,receive,failed)); }
    public static AfcHardwareIfCapture? TryStart(string endpoint,bool loopback,int channel,
      Action<AfcCapturedPcm> receive,Action<Exception> failed)
    {
      var result=new AfcHardwareIfCapture(endpoint,loopback,channel,receive,failed);
      try
      {
        if(result.started.Task.GetAwaiter().GetResult())return result;
        result.Dispose();return null;
      }
      catch { result.Dispose();throw; }
    }
    private void Run(string endpoint,bool loopback,int channel,
      Action<AfcCapturedPcm> receive,Action<Exception> failed)
    {
      try
      {
        using var enumerator=new MMDeviceEnumerator();
        using var device=enumerator.GetDevice(endpoint);
        DeviceName=device.FriendlyName;
        using var client=device.AudioClient;
        var format=client.MixFormat;
        var standard=format is WaveFormatExtensible ext?ext.ToStandardWaveFormat():format;
        int width=format.BitsPerSample/8;
        if(format.SampleRate!=48000||channel>=format.Channels||
           !(standard.Encoding==WaveFormatEncoding.IeeeFloat&&width==4||
             standard.Encoding==WaveFormatEncoding.Pcm&&width is 2 or 3 or 4))
        { started.TrySetResult(false);return; }
        client.Initialize(AudioClientShareMode.Shared,
          loopback?AudioClientStreamFlags.Loopback:AudioClientStreamFlags.None,400000,0,format,Guid.Empty);
        var source=client.AudioCaptureClient;
        long q0=Stopwatch.GetTimestamp();DateTime utc=DateTime.UtcNow;long q1=Stopwatch.GetTimestamp();
        var clock=new AfcSampleClock((long)((q0+(q1-q0)*.5)*10000000.0/Stopwatch.Frequency),utc);
        client.Start();
        try
        {
          started.TrySetResult(true);
          while(!stop.IsCancellationRequested)
          {
            while(!stop.IsCancellationRequested&&source.GetNextPacketSize()>0)
            {
              var ptr=source.GetBuffer(out int frames,out var flags,out long position,out long qpc);
              var pcm=new float[frames];
              try
              {
                if(frames>0&&(flags&AudioClientBufferFlags.Silent)==0)
                {
                  var bytes=new byte[checked(frames*format.BlockAlign)];
                  Marshal.Copy(ptr,bytes,0,bytes.Length);
                  for(int i=0;i<frames;i++)
                  {
                    int first=channel<0?0:channel,last=channel<0?format.Channels:channel+1;
                    double sum=0;
                    for(int ch=first;ch<last;ch++)
                    {
                      var d=bytes.AsSpan(i*format.BlockAlign+ch*width,width);
                      sum+=standard.Encoding==WaveFormatEncoding.IeeeFloat
                        ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d))
                        : width switch {2=>BinaryPrimitives.ReadInt16LittleEndian(d)/32768.0,
                          3=>((d[0]|d[1]<<8|d[2]<<16)<<8>>8)/8388608.0,
                          _=>BinaryPrimitives.ReadInt32LittleEndian(d)/2147483648.0};
                    }
                    pcm[i]=(float)(sum/(last-first));
                  }
                }
              }
              finally { if(frames>0)source.ReleaseBuffer(frames); }
              if(frames==0)continue;
              var stamp=clock.Map(position,qpc,frames,48000,
                (flags&AudioClientBufferFlags.DataDiscontinuity)!=0,
                (flags&AudioClientBufferFlags.TimestampError)!=0,DateTime.UtcNow);
              receive(new(pcm,stamp.EndUtc,stamp.HardwareTimestamp?position:-1,stamp.Discontinuity,stamp.HardwareTimestamp));
            }
            stop.Token.WaitHandle.WaitOne(5);
          }
        }
        finally { client.Stop(); }
      }
      catch(Exception ex)
      { if(!started.TrySetException(ex)&&!stop.IsCancellationRequested)failed(ex); }
    }
    public void Dispose()
    {
      stop.Cancel();worker.GetAwaiter().GetResult();stop.Dispose();
    }
  }
}
