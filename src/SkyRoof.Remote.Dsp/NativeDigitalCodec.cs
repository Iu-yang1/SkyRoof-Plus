using System.Runtime.InteropServices;
using System.Text;
using static SkyRoof.Remote.Dsp.MfskQ65Abi;

namespace SkyRoof.Remote.Dsp;

internal sealed record NativeDigitalGeometry(uint Mode, int Seconds, int Start12k, uint Tones, float Spacing);
internal static unsafe partial class NativeDigitalCodec
{
    internal static NativeDigitalGeometry Geometry(string mode, int period = 0)
    {
        if (mfsk_abi_version() != 3) throw new InvalidDataException("Native digital requires mfsk C ABI v3.");
        if (mode == "MSK144")
        {
            if (period == 0) period = 15;
            if (period is not (5 or 10 or 15 or 30)) throw new ArgumentException("MSK144 period must be 5, 10, 15 or 30 seconds.");
            return new(20, period, 0, 2, 1000);
        }
        uint id = mode switch { "FT8" => 0u, "WSPR" => 7u, _ => throw new ArgumentException("Choose FT8, WSPR or MSK144.") };
        var info = new ModeInfo { Size = (uint)sizeof(ModeInfo) };
        Q65Codec.Check(mfsk_mode_info(id, ref info));
        if (info.Mode != id || info.SlotSeconds != (id == 0 ? 15 : 120) ||
            info.SlotSamples != info.SlotSeconds * 12000 || (info.Caps & (1UL << 18)) == 0)
            throw new InvalidDataException("Unexpected native slot geometry.");
        if (period != 0 && period != info.SlotSeconds) throw new ArgumentException("Period does not match mode.");
        return new(id, (int)info.SlotSeconds, (int)info.TxBufferStart, info.Tones, info.ToneSpacing);
    }

    internal static short[] Encode(NativeDigitalGeometry g, string message, float hz, float gain)
    {
        if (!float.IsFinite(gain) || gain is < 0 or > 1 || string.IsNullOrWhiteSpace(message))
            throw new ArgumentException("Invalid digital message or gain.");
        if (g.Mode == 20) return EncodeMsk(g, message, hz, gain);
        if (!float.IsFinite(hz) || hz <= 0 || hz + (g.Tones - 1) * g.Spacing >= 6000)
            throw new ArgumentException("Invalid AF frequency.");
        var samples = new float[g.Seconds * 48000];
        nuint count;
        fixed (float* output = samples)
            Q65Codec.Check(mfsk_encode(g.Mode, message, 0, 48000, hz, output, (nuint)samples.Length, out count));
        if (count == 0 || count > (nuint)samples.Length) throw new InvalidDataException("Invalid native waveform length.");
        return ToPcm(samples.AsSpan(0, (int)count), gain);
    }

    private static short[] ToPcm(ReadOnlySpan<float> samples, float gain)
    {
        var pcm = new short[samples.Length];
        int i = 0;
        foreach (float sample in samples)
            pcm[i++] = (short)Math.Clamp(Math.Round(sample * gain * 32768.0), -32768, 32767);
        return pcm;
    }

    internal static string Text(byte* text)
    {
        var bytes = new ReadOnlySpan<byte>(text, 64);
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }
}
