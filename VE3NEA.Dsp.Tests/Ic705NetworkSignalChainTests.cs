using MathNet.Numerics;
using SkyRoof;
using SkyRoof.AFC;
using SkyRoof.IF;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Ic705NetworkSignalChainTests
{
    private const int Rate = 48000;
    private const int SamplesPerPacket = 480;
    private const int AfCenter = 1700;
    private const int Offset = 300;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NetworkPcmReorderAndGapPreserveAfOrIfAfcTelemetryContract(bool rawIf)
    {
        var network = new IcomNetworkIfPcmPipeline();
        var chain = new SignalChain(rawIf);
        var utc = DateTime.UtcNow;
        // Frame 2 arrives before 1. The decoder must see a continuous timeline.
        foreach (int seq in new[] { 0, 2, 1 }.Concat(Enumerable.Range(3, 47)))
            foreach (var block in network.Push(Rate, Packet(seq, rawIf), utc.AddMilliseconds(seq == 1 ? 25 : seq * 10)))
                chain.Accept(block);
        Assert.Equal(24000, chain.Iq.Count);
        Assert.Equal(1, chain.Boundaries);
        Assert.Equal(0, network.MissingFrames);
        Assert.InRange(MeasureHz(chain.Iq.Skip(12000).ToArray()), -8, 8);
        Assert.InRange(Power(chain.Iq.Skip(12000).ToArray()), .05, .6);
        if (rawIf)
            Assert.InRange(MeasureHz(chain.RawIq.Skip(12000).ToArray()), AfCenter + Offset - 8, AfCenter + Offset + 8);

        // Lose exactly one datagram. No FIR, NCO or telemetry phase history
        // may be reused after the reorder timeout releases the next frame.
        Assert.Empty(network.Push(Rate, new IcomLanLpcmAudioCodec.RxFrame(51, 51, new float[SamplesPerPacket]), utc.AddMilliseconds(510)));
        var gap = Assert.Single(network.Flush(utc.AddMilliseconds(650)));
        Assert.True(gap.Discontinuity);
        chain.Accept(gap);
        Assert.Equal(2, chain.Boundaries);
        Assert.Equal(1, network.MissingFrames);
        Assert.All(chain.Iq.TakeLast(SamplesPerPacket), sample =>
        {
            Assert.Equal(0f, sample.Real);
            Assert.Equal(0f, sample.Imaginary);
        });
    }

    private static IcomLanLpcmAudioCodec.RxFrame Packet(int sequence, bool rawIf)
    {
        int hz = rawIf ? 12000 + AfCenter + Offset : AfCenter;
        float[] samples = Enumerable.Range(sequence * SamplesPerPacket, SamplesPerPacket)
            .Select(i => (float)(Math.Round(32767 * .4 * Math.Cos(Math.Tau * hz * i / Rate)) / 32767)).ToArray();
        return new((ushort)sequence, (ushort)sequence, samples);
    }

    private static double MeasureHz(Complex32[] iq)
    {
        double re = 0, im = 0;
        for (int i = 1; i < iq.Length; i++)
        {
            re += iq[i].Real * iq[i - 1].Real + iq[i].Imaginary * iq[i - 1].Imaginary;
            im += iq[i].Imaginary * iq[i - 1].Real - iq[i].Real * iq[i - 1].Imaginary;
        }
        return Math.Atan2(im, re) * Rate / Math.Tau;
    }

    private static double Power(Complex32[] iq) =>
        iq.Average(sample => (double)sample.Real * sample.Real + (double)sample.Imaginary * sample.Imaginary);

    private sealed class SignalChain(bool rawIf)
    {
        private readonly IfAfDemodulator demodulator = new(IfAfMode.Usb);
        private readonly TelemetryRealAudioIqConverter telemetry = new(AfCenter);
        private readonly TelemetryRealAudioIqConverter rawTelemetry = new(12000);
        public List<Complex32> Iq { get; } = new();
        public List<Complex32> RawIq { get; } = new();
        public int Boundaries { get; private set; }

        public void Accept(IcomNetworkIfBlock block)
        {
            if (block.Discontinuity)
            {
                Boundaries++;
                demodulator.Reset();
                telemetry.Reset();
                rawTelemetry.Reset();
            }
            if (!rawIf)
            {
                Iq.AddRange(telemetry.Convert(block.Samples));
                return;
            }
            RawIq.AddRange(rawTelemetry.Convert(block.Samples));
            float[] voice = new float[block.Samples.Length], clean = new float[voice.Length];
            const double model = 432080000;
            double correction = AfcSoftwareIfTuning.RemainingHz(1, Offset, model, model);
            demodulator.SetSoftwareCorrection(true, correction);
            demodulator.Process(block.Samples, voice, clean);
            Iq.AddRange(telemetry.Convert(clean));
        }
    }
}
