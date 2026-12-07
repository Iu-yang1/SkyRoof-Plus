using System;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV;

public sealed partial class SstvAudioReceiveSession
{
    private static void PrepareReceiveAudio(float[] samples, float[] af,
        SstvIfAudioDemodulator? ifDemod, SstvRxAudioBuffer recording,
        SstvAfFrequencyShifter shifter, int manualHz)
    {
        var raw = new float[samples.Length];
        int i = 0;
        foreach (float sample in samples)
        {
            double audio = ifDemod != null ? ifDemod.Process(sample) : sample;
            raw[i] = (float)Math.Clamp(double.IsFinite(audio) ? audio : 0, -1.0, 1.0);
            af[i] = shifter.Process(raw[i], manualHz);
            i++;
        }
        recording.Append(raw);
    }

    private static void MarkNativeHeader(SstvRxAudioBuffer recording, SstvModeSpec native, SstvVisAfcLock detected)
    {
        var mode = System.Linq.Enumerable.FirstOrDefault(SstvTxModeProfile.All, x => x.Native == native.Mode);
        if (mode == null) return;
        long start = Math.Max(0, detected.SampleCount - 900L * 48 - 64 - 240);
        recording.Mark(new(start, mode, true));
    }
}
