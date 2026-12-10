using System.Numerics;

namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplaySpectrumRequest(long FirstSample, long EndSample, int FftSize = 1024, int Rows = 128);
public sealed record ReplaySpectrumRow(long FirstSample, long EndSample, float[] Dbfs);

/// <summary>Full-range streaming FFT; peak-hold time aggregation preserves short
/// bursts. Frequency bins are FFT-shifted, from -Fs/2 inclusive to +Fs/2 exclusive.</summary>
public static class ReplaySpectrum
{
    public static void Scan(IReplayIqSource reader, ReplaySpectrumRequest request,
        Action<ReplaySpectrumRow> publish, CancellationToken token = default)
    {
        Validate(reader, request);
        long previous = reader.Position;
        try
        {
            var scan = new Scanner(reader, request);
            scan.Run(publish, token);
        }
        finally { reader.Seek(previous); }
    }

    // One FFT over the exact samples already consumed by the replay worker.
    public static float[] Instantaneous(ReadOnlySpan<float> iq)
    {
        int n = iq.Length / 2;
        if (iq.Length != n * 2 || n is < 64 or > 16384 || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT requires interleaved IQ with a power-of-two length.");
        var data = new Complex[n];
        for (int i = 0; i < n; i++)
        {
            double window = .5 - .5 * Math.Cos(2 * Math.PI * i / n);
            if (float.IsFinite(iq[2 * i]) && float.IsFinite(iq[2 * i + 1]))
                data[i] = new Complex(iq[2 * i], iq[2 * i + 1]) * window;
        }
        Fft(data);
        var dbfs = new float[n];
        for (int i = 0; i < n; i++)
            dbfs[i] = (float)(20 * Math.Log10(Math.Max(1e-9, data[(i + n / 2) % n].Magnitude / (n / 2.0))));
        return dbfs;
    }

    private static void Validate(IReplayIqSource reader, ReplaySpectrumRequest r)
    {
        if (r.FirstSample < 0 || r.EndSample <= r.FirstSample || r.EndSample > reader.SampleCount ||
            r.FftSize is < 64 or > 16384 || (r.FftSize & (r.FftSize - 1)) != 0 ||
            r.Rows is < 1 or > 4096)
            throw new ArgumentException("Invalid spectrum viewport.");
    }

    private sealed class Scanner
    {
        private readonly IReplayIqSource _reader;
        private readonly ReplaySpectrumRequest _request;
        private readonly float[] _input;
        private readonly Complex[] _fft;
        private readonly double[] _window;
        private readonly float[] _peak;
        private readonly double _gain;

        internal Scanner(IReplayIqSource reader, ReplaySpectrumRequest request)
        {
            _reader = reader;
            _request = request;
            int n = request.FftSize;
            _input = new float[n * 2];
            _fft = new Complex[n];
            _window = Enumerable.Range(0, n).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)).ToArray();
            _gain = _window.Sum();
            _peak = new float[n];
        }

        internal void Run(Action<ReplaySpectrumRow> publish, CancellationToken token)
        {
            long duration = _request.EndSample - _request.FirstSample;
            // Every source sample belongs to a tile. Reduce the number of tiles for short recordings.
            int rows = (int)Math.Min(_request.Rows, Math.Max(1, duration / _request.FftSize));
            _reader.Seek(_request.FirstSample);
            for (int row = 0; row < rows; row++)
            {
                token.ThrowIfCancellationRequested();
                long first = _reader.Position;
                long end = _request.FirstSample + (long)((Int128)duration * (row + 1) / rows);
                Array.Fill(_peak, -180);
                while (_reader.Position < end)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Read((int)Math.Min(_request.FftSize, end - _reader.Position));
                    Transform(count);
                }
                publish(new(first, end, (float[])_peak.Clone()));
            }
        }

        private int Read(int count)
        {
            int received = 0;
            while (received < count)
            {
                int got = _reader.Read(_input.AsSpan(received * 2, (count - received) * 2));
                if (got == 0) throw new EndOfStreamException("Recording changed during spectrum scan.");
                received += got;
            }
            return received;
        }

        private void Transform(int count)
        {
            Array.Clear(_fft);
            for (int i = 0; i < count; i++)
            {
                float re = _input[2 * i], im = _input[2 * i + 1];
                if (float.IsFinite(re) && float.IsFinite(im))
                    _fft[i] = new Complex(re, im) * _window[i];
            }
            Fft(_fft);
            int n = _fft.Length;
            for (int i = 0; i < n; i++)
            {
                Complex v = _fft[(i + n / 2) % n];
                double magnitude = v.Magnitude / _gain;
                float db = (float)(20 * Math.Log10(Math.Max(1e-9, magnitude)));
                _peak[i] = Math.Max(_peak[i], db);
            }
        }
    }

    private static void Fft(Complex[] data)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int width = 2; width <= n; width <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / width);
            int half = width / 2;
            for (int start = 0; start < n; start += width)
            {
                Complex w = Complex.One;
                for (int k = 0; k < half; k++)
                {
                    Complex a = data[start + k], b = data[start + k + half] * w;
                    data[start + k] = a + b;
                    data[start + k + half] = a - b;
                    w *= step;
                }
            }
        }
    }
}
