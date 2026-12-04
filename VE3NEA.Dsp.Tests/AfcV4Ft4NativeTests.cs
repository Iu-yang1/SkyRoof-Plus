using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4Ft4NativeTests
{
    [Fact]
    public void NativeGfskSupportsEarlySyncAndLaterMessageConfirmation()
    {
        const int rate = NativeFT4Coder.SAMPLING_RATE;
        const string message = "K1ABC W1XYZ FN31";
        var text = new byte[NativeFT4Coder.ENCODE_MESSAGE_LENGTH + 1];
        Encoding.ASCII.GetBytes(message).CopyTo(text, 0);
        var waveform = new float[NativeFT4Coder.ENCODE_SAMPLE_COUNT];
        float frequency = 1500;
        NativeFT4Coder.encode_ft4(text, ref frequency, waveform);
        var slot = new float[NativeFT4Coder.DECODE_SAMPLE_COUNT];
        waveform.CopyTo(slot, rate / 2);
        var pcm = new float[slot.Length];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = slot[i] * (float)Math.Cos(2 * Math.PI * 12000 * i / rate);

        var analyzer = new AfcSignalProcessing();
        var epoch = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        bool acquired = false;
        var observations = new List<string>();
        for (int end = rate / 4; end <= rate * 12 / 10; end += rate / 10)
        {
            int start = Math.Max(0, end - rate);
            var center = epoch.AddSeconds((start + end) / (2.0 * rate));
            var observation = analyzer.Analyze(pcm.AsSpan(start, end - start),
                AfcSignalMode.FT4, center, 1, frequency,
                acquisitionPreset: AfcAcquisitionPreset.Adaptive, endSample: end);
            observations.Add($"{end/(double)rate:F2}s: {observation.IfOffsetHz:F2} Hz, q={observation.Confidence:F3}, valid={observation.HasAbsoluteReference}");
            if (observation.HasAbsoluteReference &&
                Math.Abs(observation.IfOffsetHz - frequency) <= 5)
            {
                acquired = true;
                break;
            }
        }
        Assert.True(acquired, "Native GFSK should produce a correct early Costas observation. " + string.Join("; ",observations));

        // Confirm the identity independently through the native decoder.
        // This is a test fixture, not an assertion that the live AFC target
        // is already associated with the decoder result stream.
        var messages = new List<string>();
        var stage = NativeFT4Coder.QsoStage.CALLING;
        int centerHz = 1500, upperHz = 4000;
        var myCall = new byte[NativeFT4Coder.MAX_CALL_LENGTH + 1];
        var hisCall = new byte[NativeFT4Coder.MAX_CALL_LENGTH + 1];
        Encoding.ASCII.GetBytes("K1ABC").CopyTo(myCall, 0);
        Encoding.ASCII.GetBytes("W1XYZ").CopyTo(hisCall, 0);
        NativeFT4Coder.DecodedMessageCallback callback = ptr =>
        {
            if (Marshal.PtrToStringAnsi(ptr) is { } decoded) messages.Add(decoded);
        };
        NativeFT4Coder.decode_ft4(slot, ref stage, ref centerHz, ref upperHz,
            myCall, hisCall, callback);
        GC.KeepAlive(callback);
        Assert.Contains(messages, decoded => decoded.Contains(message, StringComparison.Ordinal));
        var identity = AfcFt4IdentityCapture.Decode((float[])pcm.Clone(),
            new(AfcSignalMode.FT4,epoch.AddSeconds(.65),1,frequency,2,.99,true,
                Ft4FrameUtc:epoch.AddSeconds(.5),Ft4Axis:1),epoch);
        Assert.Equal(message,identity?.Message);
    }

    [Fact]
    public void NativeIdentityCompensatesMidSlotCatStep()
    {
        const int rate=NativeFT4Coder.SAMPLING_RATE;
        const string message="K1ABC W1XYZ FN31";
        var text=new byte[NativeFT4Coder.ENCODE_MESSAGE_LENGTH+1];
        Encoding.ASCII.GetBytes(message).CopyTo(text,0);
        var wave=new float[NativeFT4Coder.ENCODE_SAMPLE_COUNT];
        float hz=1500;
        NativeFT4Coder.encode_ft4(text,ref hz,wave);
        var pcm=new float[NativeFT4Coder.DECODE_SAMPLE_COUNT];
        double phase=0;
        for(int i=0;i<pcm.Length;i++)
        {
            int j=i-rate/2;
            if(j>=0&&j<wave.Length)pcm[i]=wave[j]*(float)Math.Cos(phase);
            phase+=2*Math.PI*(12000+(i>=rate*2?-80:0))/rate;
        }
        var epoch=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc);
        var obs=new AfcObservation(AfcSignalMode.FT4,epoch.AddSeconds(3),3,1420,2,.99,true,
            Ft4FrameUtc:epoch.AddSeconds(.5),Ft4Axis:1,TargetTrackId:1);
        var motion=new[]{new AfcReceiverMotion(epoch,0),new AfcReceiverMotion(epoch.AddSeconds(2),-80)};
        var identity=AfcFt4IdentityCapture.Decode(pcm,obs,epoch,receiverMotion:motion);
        Assert.Equal(message,identity?.Message);
    }
}
