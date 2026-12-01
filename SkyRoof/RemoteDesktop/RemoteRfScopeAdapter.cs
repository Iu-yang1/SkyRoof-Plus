using SkyRoof.Remote.Foundation.IcomLan;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal static class RemoteRfScopeAdapter
{
    internal static IcomScopeFrame? Decode(StationSignalKind kind, StationSignalFrame frame)
    {
        byte band = kind == StationSignalKind.StationSignalRfMain ? (byte)0 :
            kind == StationSignalKind.StationSignalRfSub ? (byte)1 : byte.MaxValue;
        if (band > 1 || !IcomLanRfScopeFrame.TryDecode(frame.Payload.Span, out var wire) ||
            wire is null || wire.Band != band) return null;
        long span = wire.UpperHz - wire.LowerHz;
        return new IcomScopeFrame
        {
            Scope = band, Mode = wire.Mode, OutOfRange = wire.OutOfRange,
            FrequencyAHz = wire.Mode == 0 ? wire.LowerHz + span / 2 : wire.LowerHz,
            FrequencyBHz = wire.Mode == 0 ? span : wire.UpperHz,
            DivisionCurrent = 1, DivisionMaximum = 1, SweepComplete = true,
            Samples = wire.Samples, TimestampUtc = DateTime.UtcNow
        };
    }
}
