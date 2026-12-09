using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Telemetry;

internal static class ReplayAnalysisProbe
{
    internal static void Run()
    {
        VerifyTrack();
        VerifySpectrum();
        VerifyInstantaneous();
        VerifyAfc();
        VerifyFskPair();
        VerifyCrossCapture();
    }

    private static void VerifyTrack()
    {
        const int rate = 48000, count = 24000;
        var track = new ReplayFrequencyTrack([new(0, -2000), new(count, 4000)]);
        Check(Math.Abs(track.At(count / 2) - 1000) < 1e-9);
        float[] data = new float[count * 2];
        double phase = 0;
        for (int n = 0; n < count; n++)
        {
            var (sin, cos) = Math.SinCos(phase);
            data[2 * n] = (float)cos;
            data[2 * n + 1] = (float)sin;
            phase += 2 * Math.PI * (track.At(n) + track.At(n + 1)) / (2 * rate);
        }
        float[] whole = (float[])data.Clone();
        new ReplayFrequencyMixer(track, rate, 0).Process(whole);
        var mixer = new ReplayFrequencyMixer(track, rate, 0);
        for (int at = 0; at < data.Length; at += 514)
            mixer.Process(data.AsSpan(at, Math.Min(514, data.Length - at)));
        Check(whole.SequenceEqual(data));
        for (int n = 0; n < count; n++)
            Check(Math.Abs(data[2 * n] - 1) < 1e-4 && Math.Abs(data[2 * n + 1]) < 1e-4);
    }

    private static void VerifyInstantaneous()
    {
        const int n = 1024;
        var iq = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * 128 * i / n);
            iq[2 * i] = .5f * (float)cos;
            iq[2 * i + 1] = .5f * (float)sin;
        }
        var bins = ReplaySpectrum.Instantaneous(iq);
        Check(bins.Length == n && Array.IndexOf(bins, bins.Max()) == n / 2 + 128);
        Check(Math.Abs(bins[n / 2 + 128] + 6.0206) < .02);
    }

    private static void VerifySpectrum()
    {
        string path = Path.GetTempFileName();
        try
        {
            const int rate = 48000, fft = 1024, count = fft * 8;
            using (var output = new BinaryWriter(File.Create(path)))
            {
                for (int n = 0; n < count; n++)
                {
                    var (sin, cos) = Math.SinCos(2 * Math.PI * 128 * n / fft);
                    // A short burst only in the third FFT. Peak aggregation must retain it.
                    float amplitude = n >= 2 * fft && n < 3 * fft ? 0.5f : 0;
                    output.Write(amplitude * (float)cos);
                    output.Write(amplitude * (float)sin);
                }
            }
            using var reader = ReplayIqReader.OpenRaw(path, new(rate, ReplayIqEncoding.Cf32));
            reader.Seek(17);
            var rows = new List<ReplaySpectrumRow>();
            ReplaySpectrum.Scan(reader, new(0, count, fft, 2), rows.Add);
            Check(reader.Position == 17 && rows.Count == 2);
            Check(rows[0].FirstSample == 0 && rows[1].EndSample == count);
            Check(Math.Abs(rows[0].Dbfs[fft / 2 + 128] + 6.0206) < 0.02);
            Check(rows[1].Dbfs.Max() < -100);
        }
        finally { File.Delete(path); }
    }

    private static void VerifyAfc()
    {
        string path = Path.GetTempFileName();
        try
        {
            const int rate = 48000;
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                double phase = 0;
                for (int n = 0; n < rate * 3; n++)
                {
                    double hz = n < rate ? 1300 : 1500;
                    var (sin, cos) = Math.SinCos(phase);
                    float amplitude = n < rate * 2 ? .4f : 0;
                    writer.Write(amplitude * (float)cos); writer.Write(amplitude * (float)sin);
                    phase += 2 * Math.PI * hz / rate;
                }
            }
            using var reader = ReplayIqReader.OpenRaw(path, new(rate, ReplayIqEncoding.Cf32));
            var result = ReplayAfcEstimator.Estimate(reader, new(0, reader.SampleCount, 1000, null, false, 800, 300, 8));
            Check(result.LockedRows == 2 && result.TotalRows == 3);
            var track = new ReplayFrequencyTrack(result.Points);
            Check(Math.Abs(track.At(rate / 2) - 300) < 15);
            Check(Math.Abs(track.At(rate + rate / 2) - 500) < 15);
            var mirrored = ReplayAfcEstimator.Estimate(reader, new(0, reader.SampleCount, -1000, null, true, 800, 300, 8));
            Check(mirrored.LockedRows == 2 && Math.Abs(mirrored.Points[1].OffsetHz + 300) < 15);
            var acquired = ReplayAutoTune.Estimate(reader, new(0, rate, 0, 0, 300, false));
            Check(acquired.Basis == "spectral-candidate" && Math.Abs(acquired.OffsetHz - 1300) < 20);
            var inverted = ReplayAutoTune.Estimate(reader, new(0, rate, 0, 0, 300, true));
            Check(Math.Abs(inverted.OffsetHz + 1300) < 20);
            var silent = ReplayAutoTune.Estimate(reader, new(rate * 2, reader.SampleCount, 125, 0, 300, false));
            Check(silent.Basis == "no-confident-candidate" && silent.OffsetHz == 125);
            var quiet = ReplayAfcEstimator.Estimate(reader, new(rate * 2, reader.SampleCount, 1000, null, false, 800, 300, 8));
            Check(quiet.LockedRows == 0 && quiet.Points.All(p => p.OffsetHz == 0));
        }
        finally { File.Delete(path); }
    }

    private static void VerifyFskPair()
    {
        string path = Path.GetTempFileName();
        try
        {
            const int rate = 48000;
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                double phase = 0;
                for (int n = 0; n < rate * 2; n++)
                {
                    double hz = 1500 + ((n / 2400) % 2 == 0 ? 820 : -820);
                    var (sin, cos) = Math.SinCos(phase);
                    var (interferenceSin, interferenceCos) = Math.SinCos(2 * Math.PI * 8000 * n / rate);
                    writer.Write((float)(.15 * cos + .65 * interferenceCos));
                    writer.Write((float)(.15 * sin + .65 * interferenceSin));
                    phase += 2 * Math.PI * hz / rate;
                }
            }
            using var reader = ReplayIqReader.OpenRaw(path, new(rate, ReplayIqEncoding.Cf32));
            var acquired = ReplayAutoTune.Estimate(reader, new(0, reader.SampleCount, 0, 0, 2040, false, 820));
            Check(acquired.Basis == "fsk-tone-pair" && Math.Abs(acquired.OffsetHz - 1500) < 60);
            var inverted = ReplayAutoTune.Estimate(reader, new(0, reader.SampleCount, 0, 0, 2040, true, 820));
            Check(inverted.Basis == "fsk-tone-pair" && Math.Abs(inverted.OffsetHz + 1500) < 60);
            var afc = ReplayAfcEstimator.Estimate(reader, new(0, reader.SampleCount, 1000, null, false, 2000, 2040, 8, 820));
            Check(afc.LockedRows == 2 && Math.Abs(afc.Points[1].OffsetHz - 500) < 60);
        }
        finally { File.Delete(path); }
    }

    private static void VerifyCrossCapture()
    {
        var capture = new Arica2CrossCapture();
        static byte[] Packet(int command, int index, int seed)
        {
            var packet = new byte[100];
            packet[0] = (byte)command;
            packet[1] = (byte)(index >> 3);
            packet[2] = (byte)(index << 5);
            var random = new Random(seed);
            random.NextBytes(packet.AsSpan(3));
            return packet;
        }
        foreach (int index in new[] { 1, 2, 3 }) capture.Accept("first", Packet(0x76, index, index));
        foreach (int index in new[] { 1, 2, 4 }) capture.Accept("second", Packet(0x76, index, index));
        foreach (int index in new[] { 1, 2, 5 }) capture.Accept("different-image", Packet(0x76, index, index + 10));
        var recovered = capture.Recover().ToArray();
        var merged = recovered.Single(x => x.Sources.Count == 2);
        Check(merged.Progress.Received == 4 && merged.Sources.All(s => s.AttemptId != "different-image"));
        Check(recovered.Any(x => x.Sources.Count == 1 && x.Anchor.AttemptId == "different-image"));
        // A conflicting duplicate revokes the cross-recording association.
        capture.Accept("second", Packet(0x76, 2, 1234));
        Check(capture.Recover().All(x => x.Sources.Count == 1));
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Replay frequency / FFT regression.");
    }
}
