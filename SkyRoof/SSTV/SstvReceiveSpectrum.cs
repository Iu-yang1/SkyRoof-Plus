using System;

namespace SkyRoof.SSTV;

internal sealed class SstvReceiveSpectrum
{
    private readonly float[] window = new float[2048];
    private int write, filled, interval;

    public void Push(ReadOnlySpan<float> af, Action<float[]>? publish)
    {
        foreach (float sample in af)
        {
            window[write++] = sample;
            if (write == window.Length) write = 0;
            if (filled < window.Length) filled++;
        }
        interval += af.Length;
        if (filled < window.Length || interval < 9600 || publish == null) return;
        interval = 0;
        float[] snapshot = new float[window.Length];
        int tail = window.Length - write;
        Array.Copy(window, write, snapshot, 0, tail);
        if (write > 0) Array.Copy(window, 0, snapshot, tail, write);
        publish(SstvToneSpectrum.Measure(snapshot));
    }

    public void Reset()
    {
        write = filled = interval = 0;
        Array.Clear(window);
    }
}
