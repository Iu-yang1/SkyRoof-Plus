using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using SkyRoof.SSTV;
using VE3NEA.SkySSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

// Direct frequency-domain fixtures: no SkyRoof TX encoder, VIS encoder or
// color-conversion function is used to generate the expected RGB values.
// Mode dimensions and segment durations come from the production catalogue;
// independent on-air recordings are a separate acceptance requirement.
public sealed class SstvReferenceRasterTests
{
    public static IEnumerable<object[]> Modes => SstvTxModeProfile.All.Select(m => new object[] { m.Name });

    [Fact]
    public void EverySupportedModeIsExercised()
    {
        Assert.Equal(43, SstvTxModeProfile.All.Count());
        Assert.Equal(43, Modes.Select(row => (string)row[0]).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void DirectToneSegmentsRestoreColorAndScanGeometry(string name)
    {
        var mode = SstvTxModeProfile.All.Single(m => m.Name == name);
        var timing = SstvRasterTiming.For(mode);
        using var image = new Bitmap(mode.Width, mode.Height);
        var renderer = new SstvNativeRasterRenderer();
        for (int line = 0; line < 2; line++)
        {
            var fixture = BuildLine(mode, line);
            Assert.InRange(fixture.DurationMs, timing.LineMs - .025, timing.LineMs + .025);
            if (mode.Native != null) renderer.Render(image, mode, line, fixture.Samples);
            else SstvOfflineRasterDecoder.RenderLine(image, mode, line, fixture.Samples);
        }
        Color left = image.GetPixel(mode.Width / 4, 0);
        Color right = image.GetPixel(mode.Width * 3 / 4, 0);
        Assert.True(right.R > left.R + 35, name + ": horizontal scan direction");
        Assert.True(right.G > left.G + 35, name + ": luma direction");
        if (mode.Extra?.Layout == SstvExtraLayout.RobotBw)
        {
            Assert.Equal(left.R, left.G);
            Assert.Equal(left.G, left.B);
        }
        else
        {
            Assert.True(right.R > right.B + 25, name + ": red/blue component ordering");
        }
    }

    private static ToneLine BuildLine(SstvTxModeProfile mode, int line)
    {
        var result = new ToneLine();
        if (mode.Native is { } native)
            NativeLine(result, SstvModes.Get(native), line);
        else if (mode.Rgb is { } rgb)
            RgbLine(result, rgb);
        else
            ExtraLine(result, mode.Extra!);
        return result;
    }

    private static void NativeLine(ToneLine f, SstvModeSpec s, int line)
    {
        f.Tone(s.SyncMs, 1200);
        f.Tone(s.SyncPorchMs, 1500);
        f.Ramp(s.ScanYMs, 1620, 2020);
        if (s.Layout == SstvColorLayout.Pd)
        {
            f.Tone(s.ScanChromaMs, 2060);
            f.Tone(s.ScanChromaMs, 1740);
            f.Ramp(s.ScanYMs, 1620, 2020);
            return;
        }
        f.Tone(s.SepMs, line % 2 == 0 ? 1500 : 2300);
        f.Tone(s.SepPorchMs, 1900);
        f.Tone(s.ScanChromaMs, line % 2 == 0 || s.Layout == SstvColorLayout.Robot72 ? 2060 : 1740);
        if (s.Layout == SstvColorLayout.Robot72)
        {
            f.Tone(s.SepMs, 2300);
            f.Tone(s.SepPorchMs, 1900);
            f.Tone(s.ScanChromaMs, 1740);
        }
    }

    private static void RgbLine(ToneLine f, SstvRgbTxSpec s)
    {
        if (s.Layout == SstvRgbTxLayout.Scottie)
        {
            f.Tone(1.5, 1500); f.Ramp(s.ScanMs, 1560, 1960);
            f.Tone(1.5, 1500); f.Ramp(s.ScanMs, 1500, 1700);
            f.Tone(9, 1200); f.Tone(1.5, 1500); f.Ramp(s.ScanMs, 1700, 2300);
            return;
        }
        f.Tone(s.SyncMs, 1200); f.Tone(s.PorchMs, 1500);
        if (s.Layout == SstvRgbTxLayout.Martin)
        {
            f.Ramp(s.ScanMs, 1560, 1960); f.Tone(s.PorchMs, 1500);
            f.Ramp(s.ScanMs, 1500, 1700); f.Tone(s.PorchMs, 1500);
            f.Ramp(s.ScanMs, 1700, 2300); f.Tone(s.PorchMs, 1500);
        }
        else
            RgbComponents(f, s.ScanMs, false);
    }

    private static void ExtraLine(ToneLine f, SstvExtraTxSpec s)
    {
        bool narrow = s.Narrow;
        f.Tone(s.SyncMs, narrow ? 1900 : 1200);
        f.Tone(s.PorchMs, narrow ? 2044 : 1500);
        double t = s.ScanMs;
        switch (s.Layout)
        {
            case SstvExtraLayout.P:
                f.Ramp(t, 1700, 2300); f.Tone(s.PorchMs, 1500);
                f.Ramp(t, 1560, 1960); f.Tone(s.PorchMs, 1500);
                f.Ramp(t, 1500, 1700); f.Tone(s.PorchMs, 1500);
                break;
            case SstvExtraLayout.Mp:
            case SstvExtraLayout.NarrowMp:
                f.Ramp(t, narrow ? 2082 : 1620, narrow ? 2210 : 2020);
                f.Tone(t, narrow ? 2223 : 2060);
                f.Tone(t, narrow ? 2121 : 1740);
                f.Ramp(t, narrow ? 2082 : 1620, narrow ? 2210 : 2020);
                break;
            case SstvExtraLayout.Mr:
            case SstvExtraLayout.Robot24:
                double gap = s.Layout == SstvExtraLayout.Mr ? .1 : 4;
                f.Ramp(t, 1620, 2020); f.Tone(gap, 1500);
                f.Tone(t / 2, 2060); f.Tone(gap, 2300);
                f.Tone(t / 2, 1740);
                if (s.Layout == SstvExtraLayout.Mr) f.Tone(.1, 1740);
                break;
            case SstvExtraLayout.RobotBw:
                f.Ramp(t, 1620, 2020);
                break;
            case SstvExtraLayout.NarrowMc:
            case SstvExtraLayout.Avt:
                RgbComponents(f, t, narrow);
                break;
        }
    }

    private static void RgbComponents(ToneLine f, double t, bool narrow)
    {
        f.Ramp(t, narrow ? 2108 : 1700, 2300);
        f.Ramp(t, narrow ? 2063 : 1560, narrow ? 2191 : 1960);
        f.Ramp(t, narrow ? 2044 : 1500, narrow ? 2108 : 1700);
    }

    private sealed class ToneLine
    {
        private readonly List<float> samples = new();
        public double DurationMs { get; private set; }
        public float[] Samples => samples.ToArray();
        internal void Tone(double ms, float hz)
        {
            DurationMs += ms;
            int count = (int)Math.Round(DurationMs * 48) - samples.Count;
            samples.AddRange(Enumerable.Repeat(hz, count));
        }
        internal void Ramp(double ms, float left, float right)
        {
            Tone(ms / 2, left);
            Tone(ms / 2, right);
        }
    }
}
