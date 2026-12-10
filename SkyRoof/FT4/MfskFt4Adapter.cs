using System.Runtime.InteropServices;
using System.Text;
using static SkyRoof.Remote.Dsp.MfskQ65Abi;
using SkyRoof.Remote.Dsp;

namespace VE3NEA;

internal static unsafe class MfskFt4Adapter
{
    private const uint Mode = 1;
    private const uint Rate = 48000;

    public static void Encode(byte[] message, float hz, float[] audio)
    {
        EnsureAbi();
        string text = ReadAscii(message);
        if (string.IsNullOrWhiteSpace(text)) { Array.Clear(audio); return; }
        fixed (float* output = audio)
        {
            Q65Codec.Check(mfsk_encode(Mode, text, 0, Rate, hz, output, (nuint)audio.Length, out nuint count));
            if (count != (nuint)audio.Length) throw new InvalidDataException("MFSK FT4 waveform geometry changed.");
        }
    }

    public static void Decode(float[] audio, NativeFT4Coder.QsoStage stage, int center, int upper,
        (byte[] MyCall, byte[] HisCall) calls, NativeFT4Coder.DecodedMessageCallback callback)
    {
        EnsureAbi();
        var p = new Params { Size = (uint)sizeof(Params) };
        Q65Codec.Check(mfsk_params_init(Mode, ref p));
        p.QsoProgress = (uint)stage;
        p.RxFrequency = center;
        p.BandHi = upper;
        CopyCall(calls.MyCall, p.MyCall);
        CopyCall(calls.HisCall, p.HisCall);
        nint decoder = mfsk_decoder_open(Mode, ref p, 0, out int status);
        if (decoder == 0)
        {
            Q65Codec.Check(status);
            throw new InvalidDataException("MFSK FT4 decoder open returned null.");
        }
        try
        {
            // The legacy desktop supplies the first 6.048 s; the complete FT4
            // waveform fits there. Preserve the early decode interface.
            var slot = new float[360000];
            audio.CopyTo(slot, 0);
            var rows = new Row[64];
            status = DecodeRows(decoder, slot, rows, out nuint count);
            if (count > (nuint)rows.Length)
            {
                rows = new Row[checked((int)count)];
                status = DecodeRows(decoder, slot, rows, out count);
            }
            Q65Codec.Check(status, decoder);
            for (int i = 0; i < (int)count; i++) Emit(rows[i], callback);
        }
        finally { mfsk_decoder_close(decoder); }
    }

    private static int DecodeRows(nint decoder, float[] slot, Row[] rows, out nuint count)
    {
        fixed (float* samples = slot)
        fixed (Row* result = rows)
        {
            result[0].Size = (uint)sizeof(Row);
            return mfsk_decoder_decode_f32(decoder, samples, (nuint)slot.Length, Rate, long.MinValue,
                result, (nuint)rows.Length, out count);
        }
    }

    private static void Emit(Row row, NativeFT4Coder.DecodedMessageCallback callback)
    {
        var bytes = new ReadOnlySpan<byte>(row.Text, 64);
        int end = bytes.IndexOf((byte)0);
        string text = Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
        int snr = Math.Clamp((int)Math.Round(row.Snr), -99, 99);
        double dt = Math.Clamp(row.Dt, -9.9, 9.9);
        int hz = Math.Clamp((int)Math.Round(row.Frequency), 0, 9999);
        string line = FormattableString.Invariant($"       {snr,3} {dt,4:F1} {hz,4} +  {text}");
        nint ptr = Marshal.StringToHGlobalAnsi(line);
        try { callback(ptr); }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static string ReadAscii(byte[] value)
    {
        int end = Array.IndexOf(value, (byte)0);
        return Encoding.ASCII.GetString(value, 0, end < 0 ? value.Length : end).Trim();
    }

    private static void CopyCall(byte[] source, byte* destination)
    {
        var buffer = new Span<byte>(destination, 16);
        buffer.Clear();
        Encoding.ASCII.GetBytes(ReadAscii(source), buffer);
    }

    private static void EnsureAbi()
    {
        if (mfsk_abi_version() != 3) throw new InvalidDataException("FT4 requires MFSK C ABI v3.");
    }
}
