namespace SkyRoof.Telemetry;

public sealed record Arica2PartialImage(byte[] Jpeg, IReadOnlyList<bool> RecoveredIntervals,
    bool HeaderFromTemplate, bool EndObserved)
{
    public int RecoveredCount => RecoveredIntervals.Count(x => x);
    public bool AllIntervalsObserved => RecoveredCount == RecoveredIntervals.Count;
}

/// <summary>ARICA-2 v4 camera format: baseline 640x480 4:2:2, DRI 20, 120 intervals.
 /// Missing intervals are replaced with legal neutral-gray MCUs, never reported as received.
 /// The exact camera header comes from the supplied v4 format specification.</summary>
public static class Arica2PartialJpeg
{
    private static readonly byte[] Header = Convert.FromHexString(
        "FFD8FFDB008400281B1E231E19282320232D2A282F3C64413C37373C7A575C4864917F98968E7F8C89A0B4E6C3A0AAD9AC898CC8FECAD9EDF5FEFEFE9BC0FEFEFEFAFEE6FCFEF7012A2D2D3C343C75414175F7A58CA5F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7FFC401A20000010501010101010100000000000000000102030405060708090A0B100002010303020403050504040000017D01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA0100030101010101010101010000000000000102030405060708090A0B1100020102040403040705040400010277000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728292A35363738393A434445464748494A535455565758595A636465666768696A737475767778797A82838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7E8E9EAF2F3F4F5F6F7F8F9FAFFC000110801E0028003012100021101031101FFDD00040014FFDA000C03010002110311003F00");
    public const int IntervalCount = 120;
    public static byte[] CameraHeader() => Header.ToArray();
    // 2 luminance blocks: DC0=00, EOB=1010; 2 chroma blocks: DC0=00,EOB=00.
    // 20 bits per MCU, 20 MCUs per interval, exactly 50 bytes.
    private static readonly byte[] NeutralInterval = Enumerable.Range(0, 10)
        .SelectMany(_ => new byte[] { 0x28, 0xA0, 0x02, 0x8A, 0x00 }).ToArray();

    /// <summary>Input is a ring of 325 RF payloads, each 97 bytes. -1 denotes an erasure.
    /// Recovery requires an observed SOI and a matching camera header; unknown header bytes
    /// may be supplied from the template. Complete scan intervals require both boundaries.</summary>
    public static Arica2PartialImage? Recover(IReadOnlyList<int> ring)
    {
        const int capacity = 325 * 97;
        if (ring.Count != capacity) throw new ArgumentException("Unexpected ring size.", nameof(ring));
        int Read(int pos) => ring[(pos % capacity + capacity) % capacity];
        int Data(int origin, int offset) => Read(origin + 1 + offset / 96 * 97 + offset % 96);
        for (int origin = 0; origin < capacity; origin++)
        {
            if (Data(origin, 0) != 0xFF || Data(origin, 1) != 0xD8) continue;
            if (Read(origin) is not (0 or -1)) continue;
            bool synthesized = false, match = true;
            for (int i = 0; i < Header.Length; i++)
            {
                int actual = Data(origin, i);
                if (actual < 0) synthesized = true;
                else if (actual != Header[i]) { match = false; break; }
            }
            if (!match) continue;
            var (intervals, endObserved) = ReadIntervals(offset => Read(origin + offset),
                offset => Data(origin, offset));
            if (BuildImage(intervals, synthesized, endObserved) is { } image) return image;
        }
        return null;
    }

    private static (byte[]?[] Intervals, bool EndObserved) ReadIntervals(Func<int, int> read, Func<int, int> dataAt)
    {
        var intervals = new byte[]?[IntervalCount];
        bool endObserved = false;
        int count = 0;
        bool countKnown = true, intervalStartKnown = true, ff = false;
        var data = new List<byte>();
        // Offset traverses exactly one ring without the counter bytes. Counter at
        // a block boundary anchors the absolute number of preceding restart markers.
        for (int offset = Header.Length; offset < 325 * 96; offset++)
        {
            if (offset % 96 == 0)
            {
                int anchor = read(offset / 96 * 97);
                if (anchor is < 0 or >= IntervalCount)
                {
                    countKnown = intervalStartKnown = ff = false;
                    data.Clear();
                }
                else if (!countKnown || anchor != count)
                {
                    count = anchor;
                    countKnown = true;
                    intervalStartKnown = ff = false;
                    data.Clear();
                }
            }
            int value = dataAt(offset);
            if (value < 0)
            {
                countKnown = intervalStartKnown = ff = false;
                data.Clear();
                continue;
            }
            if (ff && value is >= 0xD0 and <= 0xD7)
            {
                if (countKnown && (count & 7) == value - 0xD0 && count < IntervalCount - 1)
                {
                    if (intervalStartKnown && data.Count > 1)
                        intervals[count] ??= data.Take(data.Count - 1).ToArray();
                    count++;
                    intervalStartKnown = true;
                }
                else
                {
                    countKnown = intervalStartKnown = false;
                }
                data.Clear();
                ff = false;
                continue;
            }
            if (ff && value == 0xD9)
            {
                endObserved = true;
                if (countKnown && count == IntervalCount - 1 && intervalStartKnown && data.Count > 1)
                    intervals[count] ??= data.Take(data.Count - 1).ToArray();
                break;
            }
            if (ff && value != 0 && value != 0xFF)
            {
                countKnown = intervalStartKnown = false;
                data.Clear();
            }
            if (intervalStartKnown) data.Add((byte)value);
            ff = value == 0xFF;
        }
        return (intervals, endObserved);
    }

    private static Arica2PartialImage? BuildImage(byte[]?[] intervals, bool synthesized, bool endObserved)
    {
        var recovered = intervals.Select(x => x != null).ToArray();
        if (!recovered.Any(x => x)) return null;
        var jpeg = new List<byte>(Header);
        for (int i = 0; i < IntervalCount; i++)
        {
            jpeg.AddRange(intervals[i] ?? NeutralInterval);
            jpeg.Add(0xFF);
            jpeg.Add(i == IntervalCount - 1 ? (byte)0xD9 : (byte)(0xD0 + i % 8));
        }
        return new Arica2PartialImage(jpeg.ToArray(), Array.AsReadOnly(recovered), synthesized, endObserved);

    }
}
