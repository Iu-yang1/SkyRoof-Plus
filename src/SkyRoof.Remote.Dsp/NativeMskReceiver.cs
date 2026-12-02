using System.Runtime.InteropServices;

namespace SkyRoof.Remote.Dsp;

internal sealed unsafe class NativeMskReceiver : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        public uint Size;
        public int Snr;
        public float Frequency;
        public uint Reserved;
        public double Time;
        public fixed byte Text[64];
    }

    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mfsk_msk144_open(uint rate, float frequency, float tolerance, uint depth, out int status);
    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mfsk_msk144_close(nint receiver);
    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mfsk_msk144_push_i16(nint receiver, short* audio, nuint count);
    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mfsk_msk144_poll(nint receiver, Row* result);
    [DllImport("mfsk", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mfsk_msk144_new_period(nint receiver);

    private nint handle;
    internal NativeMskReceiver(float hz, float tolerance)
    {
        handle = mfsk_msk144_open(48000, hz, tolerance, 2, out int status);
        Q65Codec.Check(status);
        if (handle == 0) throw new InvalidDataException("MSK144 receiver returned no handle.");
    }

    internal void NewPeriod() => Q65Codec.Check(mfsk_msk144_new_period(handle));

    internal List<Q65Decode> Push(ReadOnlySpan<short> samples)
    {
        fixed (short* audio = samples)
            Q65Codec.Check(mfsk_msk144_push_i16(handle, audio, (nuint)samples.Length));
        var rows = new List<Q65Decode>();
        var row = new Row { Size = (uint)sizeof(Row) };
        int result;
        while ((result = mfsk_msk144_poll(handle, &row)) == 1)
            rows.Add(new(NativeDigitalCodec.Text(row.Text), row.Frequency, (float)row.Time, row.Snr, 0, 0));
        Q65Codec.Check(result);
        return rows;
    }

    public void Dispose()
    {
        if (handle == 0) return;
        mfsk_msk144_close(handle);
        handle = 0;
    }
}
