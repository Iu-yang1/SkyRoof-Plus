using System.Runtime.InteropServices;

namespace SkyRoof.Remote.Dsp;

internal static unsafe partial class NativeDigitalCodec
{
    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mfsk_encode_msk144(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string call1, [MarshalAs(UnmanagedType.LPUTF8Str)] string call2,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string report, uint period, float* output, nuint capacity, out nuint count);

    private static short[] EncodeMsk(NativeDigitalGeometry g, string message, float hz, float gain)
    {
        if (hz != 1500) throw new ArgumentException("MSK144 native waveform is centered at 1500 Hz.");
        var fields = message.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3) throw new ArgumentException("MSK144 requires three message fields.");
        var audio = new float[g.Seconds * 12000];
        nuint count;
        fixed (float* output = audio)
            Q65Codec.Check(mfsk_encode_msk144(fields[0], fields[1], fields[2], (uint)g.Seconds, output, (nuint)audio.Length, out count));
        if (count == 0 || count > (nuint)audio.Length) throw new InvalidDataException("Invalid MSK144 waveform length.");
        var result = new float[checked((int)count * 4)];
        var weights = BuildInterpolationWeights();
        for (int i = 0; i < result.Length; i++)
        {
            int center = i / 4, phase = i % 4;
            double sum = 0;
            for (int k = -16; k <= 16; k++)
            {
                int at = center + k;
                if (at >= 0 && at < (int)count) sum += audio[at] * weights[phase, k + 16];
            }
            result[i] = (float)sum;
        }
        return ToPcm(result, gain);
    }

    private static double[,] BuildInterpolationWeights()
    {
        var weights = new double[4, 33];
        for (int phase = 0; phase < 4; phase++)
        for (int k = -16; k <= 16; k++)
        {
            double d = phase / 4.0 - k;
            if (Math.Abs(d) >= 16) continue;
            double sinc = d == 0 ? 1 : Math.Sin(Math.PI * d) / (Math.PI * d);
            weights[phase, k + 16] = sinc * (0.5 + 0.5 * Math.Cos(Math.PI * d / 16));
        }
        return weights;
    }
}
