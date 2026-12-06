using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace SkyRoof.SSTV;

internal readonly record struct SstvRxFrameAnchor(long StartSample, SstvTxModeProfile Mode, bool HasVis);
internal sealed record SstvRxCapture(short[] Pcm, SstvRxFrameAnchor? Anchor, long FirstSample)
{
    public byte[] ToWav()
    {
        using var output = new System.IO.MemoryStream();
        using (var wave = new WaveFileWriter(output, new WaveFormat(48000, 16, 1)))
        {
            byte[] bytes = new byte[Pcm.Length * 2];
            Buffer.BlockCopy(Pcm, 0, bytes, 0, bytes.Length);
            wave.Write(bytes, 0, bytes.Length);
        }
        return output.ToArray();
    }

    public void SaveWav(string path)
    {
        using var wave = new WaveFileWriter(path, new WaveFormat(48000, 16, 1));
        byte[] bytes = new byte[Pcm.Length * 2];
        Buffer.BlockCopy(Pcm, 0, bytes, 0, bytes.Length);
        wave.Write(bytes, 0, bytes.Length);
    }
}

internal sealed class SstvRxAudioBuffer(int capacitySamples = 540 * 48000)
{
    private readonly object gate = new();
    private readonly Queue<short[]> blocks = new();
    private int count;
    private long total;
    private SstvRxFrameAnchor? latest;

    public void Append(ReadOnlySpan<float> audio)
    {
        if (audio.Length == 0) return;
        short[] pcm = new short[audio.Length];
        int i = 0;
        foreach (float sample in audio)
            pcm[i++] = (short)Math.Round(Math.Clamp(float.IsFinite(sample) ? sample : 0, -1, 1) * 32767);
        lock (gate)
        {
            blocks.Enqueue(pcm);
            total += pcm.Length;
            count += pcm.Length;
            while (count > capacitySamples && blocks.Count > 0)
                count -= blocks.Dequeue().Length;
            if (latest is { } anchor && anchor.StartSample < total - count) latest = null;
        }
    }

    public void Mark(SstvRxFrameAnchor anchor)
    {
        lock (gate)
        {
            if (anchor.StartSample >= total - count && anchor.StartSample <= total &&
                (latest == null || anchor.StartSample >= latest.Value.StartSample))
                latest = anchor;
        }
    }

    public SstvRxCapture Snapshot()
    {
        lock (gate)
        {
            long start = total - count;
            if (latest is { } anchor) start = Math.Max(start, anchor.StartSample);
            int skip = checked((int)(start - (total - count)));
            var pcm = new short[count - skip];
            int at = 0;
            foreach (short[] block in blocks)
            {
                int begin = Math.Min(skip, block.Length);
                skip -= begin;
                Array.Copy(block, begin, pcm, at, block.Length - begin);
                at += block.Length - begin;
            }
            return new(pcm, latest, start);
        }
    }

    public void Reset()
    {
        lock (gate) { blocks.Clear(); count = 0; total = 0; latest = null; }
    }
}
