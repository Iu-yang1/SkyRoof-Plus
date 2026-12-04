using System.Buffers.Binary;
using NAudio.Wave;
using SkyRoof.AFC;

namespace SkyRoof.Remote.Station;

// Explicit real 12 kHz IF only. No demodulated AF or RF scope conversion.
internal sealed class StationIfSamples
{
    private readonly object gate = new();
    private readonly AfcPcmRing ring = new();
    private int used => ring.Used;
    private long generation, samples, consumed;
    private DateTime lastUtc,lastSourceUtc;
    internal long Samples { get { lock (gate) return samples; } }

    internal void Accept(ReadOnlySpan<byte> bytes, WaveFormat format, int channel, DateTime utc)
    {
        if (format.SampleRate != 48000 || channel < 0 || channel >= format.Channels ||
            bytes.Length % format.BlockAlign != 0)
            throw new InvalidDataException("Station IF requires real 48 kHz PCM with a valid channel.");
        var standard = format is WaveFormatExtensible ext ? ext.ToStandardWaveFormat() : format;
        int width = format.BitsPerSample / 8;
        if (!((standard.Encoding == WaveFormatEncoding.IeeeFloat && width == 4) ||
            (standard.Encoding == WaveFormatEncoding.Pcm && width is 2 or 3 or 4)))
            throw new InvalidDataException("Unsupported station IF sample format.");
        lock (gate)
        {
            DateTime normalized=AfcPcmRing.NormalizePacketUtc(utc,lastUtc,lastSourceUtc,
                bytes.Length/format.BlockAlign,out bool discontinuity);
            if(discontinuity) ResetLocked();
            for (int i = channel * width; i + width <= bytes.Length; i += format.BlockAlign)
            {
                var sample = bytes.Slice(i, width);
                float value = standard.Encoding == WaveFormatEncoding.IeeeFloat
                    ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample))
                    : width switch
                    {
                        2 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                        3 => ((sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8) / 8388608f,
                        _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f
                    };
                ring.Append(value);
                samples++;
            }
            lastUtc = normalized;
            lastSourceUtc = utc;
        }
    }

    internal void ScheduleIdentity(AfcFt4IdentityCapture identity)
    {
        lock(gate)
            if(lastUtc!=default) identity.TrySchedule(generation,lastUtc,used,12000,CopyWindow);
    }

    private float[] CopyWindow(int tail,int count) => ring.Copy(tail,count);

    internal long Generation { get { lock(gate) return generation; } }

    internal long Reset() { lock (gate) { ResetLocked(); return generation; } }

    private void ResetLocked()
    {
        generation++;
        ring.Clear();
        consumed = samples;
        lastUtc = lastSourceUtc = default;
    }

    internal (float[] Pcm, DateTime Utc, long Generation, long EndSample)? Take(AfcTrackingProfile profile, DateTime now)
    {
        lock (gate)
        {
            if (used < profile.MinimumSamples || samples == consumed || now < lastUtc || now - lastUtc > TimeSpan.FromMilliseconds(500))
                return null;
            int n = Math.Min(used, profile.WindowSamples);
            var pcm = ring.Copy(0,n);
            consumed = samples;
            return (pcm, lastUtc.AddSeconds(-n / 96000.0), generation, samples);
        }
    }
}
