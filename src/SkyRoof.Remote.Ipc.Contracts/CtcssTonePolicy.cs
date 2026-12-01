namespace SkyRoof.Remote.Ipc;

public static class CtcssTonePolicy
{
    public static IReadOnlyList<int> StandardTones { get; } = Array.AsReadOnly(new[]
    {
        670, 719, 744, 770, 797, 825, 854, 885, 915, 948, 974, 1000, 1035, 1072,
        1109, 1148, 1188, 1230, 1273, 1318, 1365, 1413, 1462, 1514, 1567, 1622,
        1679, 1738, 1799, 1862, 1928, 2035, 2107, 2181, 2257, 2336, 2418, 2503
    });

    public static bool Valid(int tenthsHz) => tenthsHz == 0 || StandardTones.Contains(tenthsHz);
    public static bool Fm(string mode) => mode.ToUpperInvariant() is "FM" or "FM-D" or "PKTFM";
}
