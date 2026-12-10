using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SkyRoof.Orbit.Contracts;
using Xunit;

namespace VE3NEA.Dsp.Tests;

// Use the ordinary digital-mode decoder, not an auxiliary RX AFC DLL.
public sealed class Ft4WidebandEchoCalibrationTests
{
    [Fact]
    public void TwoIndependentMessagesDecodeInOnePassbandAndOwnEchoCalibrates()
    {
        const string own="K1ABC W1XYZ FN31";
        const string other="CQ W9XYZ EN50";
        const int expectedAudio=1500,echoAudio=1573;
        var slot=new float[NativeFT4Coder.DECODE_SAMPLE_COUNT];
        AddSignal(slot,own,echoAudio);
        AddSignal(slot,other,900);
        var messages=Decode(slot);
        string ownRaw=Assert.Single(messages.FindAll(x=>EchoCalibrationMath.NativeFt4Message(x)==own));
        Assert.Contains(messages,x=>EchoCalibrationMath.NativeFt4Message(x)==other);
        double received=double.Parse(ownRaw.AsSpan(16,4),NumberStyles.Float,CultureInfo.InvariantCulture);
        Assert.InRange(received,echoAudio-5,echoAudio+5);
        double expected=EchoCalibrationMath.ExpectedFt4Audio(true,1,-1,expectedAudio,0);
        Assert.True(EchoCalibrationMath.TryUpdate(0,received-expected,
            EchoCalibrationMath.Response(true,1,0,true),out long calibration));
        Assert.InRange(calibration,68L,78L);
    }

    private static void AddSignal(float[] slot,string message,float frequency)
    {
        var text=new byte[NativeFT4Coder.ENCODE_MESSAGE_LENGTH+1];
        Encoding.ASCII.GetBytes(message).CopyTo(text,0);
        var wave=new float[NativeFT4Coder.ENCODE_SAMPLE_COUNT];
        NativeFT4Coder.encode_ft4(text,ref frequency,wave);
        for(int i=0;i<wave.Length;i++)
            slot[i+NativeFT4Coder.SAMPLING_RATE/2]+=.4f*wave[i];
    }

    private static List<string> Decode(float[] slot)
    {
        var messages=new List<string>();
        var stage=NativeFT4Coder.QsoStage.CALLING;
        int centerHz=1500,upperHz=4000;
        var myCall=new byte[NativeFT4Coder.MAX_CALL_LENGTH+1];
        var hisCall=new byte[NativeFT4Coder.MAX_CALL_LENGTH+1];
        Encoding.ASCII.GetBytes("K1ABC").CopyTo(myCall,0);
        Encoding.ASCII.GetBytes("W1XYZ").CopyTo(hisCall,0);
        NativeFT4Coder.DecodedMessageCallback callback=ptr=>
        {
            if(Marshal.PtrToStringAnsi(ptr) is { } raw)messages.Add(raw);
        };
        NativeFT4Coder.decode_ft4(slot,ref stage,ref centerHz,ref upperHz,(myCall,hisCall),callback);
        GC.KeepAlive(callback);
        return messages;
    }
}
