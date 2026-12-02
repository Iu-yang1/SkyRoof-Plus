using System.Text;

namespace SkyRoof.Remote.Device;

// RC-3040S/GS-232 uses CR framing; CRLF and LF replies also occur.
// Do not wait for another byte after CR (a silent controller is valid).
internal sealed class MotorFrameReader(Stream stream)
{
    private readonly byte[] buffer = new byte[1024];
    private int offset, count;

    internal async Task<string> ReadFrameAsync(CancellationToken token)
    {
        var frame = new StringBuilder();
        while (true)
        {
            if (offset == count)
            {
                count = await stream.ReadAsync(buffer, token);
                offset = 0;
                if (count == 0) throw new IOException("Motor TCP EOF.");
            }
            byte value = buffer[offset++];
            if (value is 13 or 10)
            {
                if (frame.Length > 0) return frame.ToString();
                continue;
            }
            frame.Append((char)value);
            if (frame.Length > 1024) throw new IOException("Motor TCP frame exceeds 1024 bytes.");
        }
    }
}
