using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using SkyRoof.Remote.SignalBus;

internal static class SignalRingStress
{
    private const int Frames = 50000, Slots = 256, Payload = 4096;

    internal static void Run()
    {
        RunCase(false);
        RunCase(true);
    }

    private static void RunCase(bool paced)
    {
        string name = (paced ? "paced-" : "stress-") + Guid.NewGuid().ToString("N");
        int frames = paced ? 10000 : Frames;
        using var ring = new NamedSignalRing(name, Slots, Payload, 201);
        using var first = Start(name);
        using var second = Start(name);
        // Allow both readers to attach before writing. Each independently
        // validates bytes, sequence, loss accounting and final marker.
        Thread.Sleep(400);
        var data = new byte[Payload];
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            data.AsSpan().Fill((byte)i);
            BinaryPrimitives.WriteInt32LittleEndian(data, i);
            ring.Publish((ulong)i * 480, Stopwatch.GetTimestamp(), 48000, 480, data);
            if (paced && i % 16 == 15)
                while (clock.Elapsed.TotalSeconds < (i + 1) / 3906.25) Thread.Sleep(1);
        }
        clock.Stop();
        foreach (var reader in new[] { first, second })
        {
            if (!reader.WaitForExit(30000) || reader.ExitCode != 0)
                throw new InvalidDataException("Concurrent SignalBus reader failed.");
        }
        Console.WriteLine($"PASS: SBS{Environment.GetEnvironmentVariable("SKYROOF_SIGNALBUS_PROTOCOL") ?? "1"} two readers; {frames / clock.Elapsed.TotalSeconds:F0} publish frames/s, {frames * Payload / clock.Elapsed.TotalSeconds / 1e6:F1} MB/s; paced={paced}.");
    }

    private static Process Start(string name)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false };
        info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        info.ArgumentList.Add("stress");
        info.ArgumentList.Add(name);
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start SignalBus stress reader.");
    }

    internal static void Read(string name)
    {
        using var ring = new NamedSignalRing(name, Slots, Payload);
        var cursor = new SignalCursor();
        var clock = Stopwatch.StartNew();
        bool paced = name.StartsWith("paced-", StringComparison.Ordinal);
        int frames = paced ? 10000 : Frames;
        long seen = 0;
        var batch = new SignalFrame?[16];
        while (clock.Elapsed < TimeSpan.FromSeconds(25))
        {
            int count = ring.ReadBatch(cursor, batch);
            if (count == 0) { Thread.Yield(); continue; }
            for (int i = 0; i < count; i++)
            {
                var frame = batch[i] ?? throw new InvalidDataException("Null signal frame.");
                Verify(frame);
                seen++;
                if (frame.Sequence == frames - 1)
                {
                    if (seen + cursor.LostFrames != frames || (paced && cursor.LostFrames != 0)) throw new InvalidDataException("Signal loss accounting mismatch.");
                    Console.WriteLine($"PASS: stress reader received {seen}, lost {cursor.LostFrames}, no torn frames.");
                    return;
                }
            }
        }
        throw new TimeoutException("SignalBus stress reader did not see final sequence.");
    }

    private static void Verify(SignalFrame frame)
    {
        if (frame.StreamEpoch != 201 || frame.FirstSampleIndex != (ulong)frame.Sequence * 480 ||
            frame.Payload.Length != Payload || BinaryPrimitives.ReadInt32LittleEndian(frame.Payload) != frame.Sequence ||
            frame.Payload.AsSpan(4).ContainsAnyExcept((byte)frame.Sequence))
            throw new InvalidDataException("SignalBus stress frame was torn or mismatched.");
    }
}
