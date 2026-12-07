using System;
using System.Threading;
using NAudio.Wave;

namespace SkyRoof.SSTV;

internal static class SstvTuneWaveExporter
{
    public static void Export(string path, double frequencyHz, double seconds, CancellationToken token = default)
    {
        if (!double.IsFinite(frequencyHz) || frequencyHz < 300 || frequencyHz > 3000)
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        if (!double.IsFinite(seconds) || seconds < 1 || seconds > SstvTxPolicy.MaximumAudioDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        using var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 1));
        using var osc = new SstvWaveExporter.WaveOscillator(writer, token);
        osc.KeyedTone(frequencyHz, seconds * 1000);
        osc.Flush();
    }
}
