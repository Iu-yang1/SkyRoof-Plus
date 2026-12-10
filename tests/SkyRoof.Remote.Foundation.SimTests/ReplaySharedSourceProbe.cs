using SkyRoof.Remote.Foundation.Signals;

internal static class ReplaySharedSourceProbe
{
    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-replay-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string first = Path.Combine(root, "first.iq"), second = Path.Combine(root, "second.iq");
            Write(first, 0, 5000); Write(second, 5000, 7288);
            IReplayIqSource Open() => new ReplaySegmentedSource(
                [ReplayIqReader.OpenRaw(first, new(48000, ReplayIqEncoding.Cf32)),
                 ReplayIqReader.OpenRaw(second, new(48000, ReplayIqEncoding.Cf32))], new(null, null, []));
            using (var source = Open())
            {
                source.Seek(4998);
                float[] crossing = new float[8];
                Check(source.Read(crossing) == 4 && crossing.SequenceEqual(new float[] {4998,-4998,4999,-4999,5000,-5000,5001,-5001}));
                source.Seek(source.SampleCount);
                Check(source.Read(crossing) == 0);
            }
            using var pool = new ReplayReadPool(2);
            using var a = pool.Acquire("chain", Open);
            using var b = pool.Acquire("chain", () => throw new InvalidOperationException("Source opened twice."));
            float[] x = new float[8192], y = new float[8192];
            for (int i = 0; i < 3; i++)
            {
                Check(a.Read(x) == 4096 && b.Read(y) == 4096 && x.SequenceEqual(y));
            }
            Check(((IReplayReadMetrics)a).SourceReadSamples == 12288 && ((IReplayReadMetrics)b).SourceReadSamples == 0);
            Check(((IReplayReadMetrics)b).CacheHitSamples == 12288);
            b.Seek(0);
            Check(b.Read(y) == 4096 && y[0] == 0 && ((IReplayReadMetrics)b).SourceReadSamples == 4096);
            Check(a.Position == 12288);
            Console.WriteLine("PASS: contiguous boundary, independent cursors, exact common-source reads and bounded-cache eviction.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Write(string path, int first, int count)
    {
        using var writer = new BinaryWriter(File.Create(path));
        for (int n = first; n < first + count; n++) { writer.Write((float)n); writer.Write((float)-n); }
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("Replay shared source regression.");
    }
}
