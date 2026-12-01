using MathNet.Numerics;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class LegacyStationRuntime
{
    internal SpectrumAnalyzer<Complex32>? WidebandSpectrumAnalyzer { get; private set; }
    internal event EventHandler<DataEventArgs<float>>? WidebandSpectrumAvailable;

    internal void CreateWidebandSpectrum(int width)
    {
        DestroyWidebandSpectrum();
        Fft<Complex32>.LoadWisdom(Path.Combine(Utils.GetUserDataFolder(), "wsjtx_wisdom.dat"));
        var analyzer = new SpectrumAnalyzer<Complex32>(width, 6_000_000);
        analyzer.SpectrumAvailable += OnWidebandSpectrumAvailable;
        WidebandSpectrumAnalyzer = analyzer;
    }

    internal void DestroyWidebandSpectrum()
    {
        var analyzer = WidebandSpectrumAnalyzer;
        WidebandSpectrumAnalyzer = null;
        if (analyzer is null) return;
        analyzer.SpectrumAvailable -= OnWidebandSpectrumAvailable;
        analyzer.Dispose();
    }

    internal void ConfigureWidebandSpectrumSpeed()
    {
        var analyzer = WidebandSpectrumAnalyzer;
        if (ctx.Sdr is not null && analyzer is not null)
            analyzer.Spectrum.Step = ctx.Sdr.Info.SampleRate / ctx.Settings.Waterfall.Speed;
    }

    private void OnWidebandSpectrumAvailable(object? sender, DataEventArgs<float> e) =>
        WidebandSpectrumAvailable?.Invoke(sender, e);
}
