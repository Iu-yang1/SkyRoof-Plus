using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal static class TelemetryFrameFields
{
    internal static IEnumerable<(string Name, string Value)> Describe(TelemetryRxConfiguration config, Frame frame, bool inner) =>
        inner ? AsrtuTmShortKissTransport.DescribeSpacePacket(frame.Bytes) :
        frame.CrcValid != false && frame.Framing == Framing.AO40FEC && config.NoradId == 39444 ? Funcube1Telemetry.Describe(frame.Bytes) :
        frame.CrcValid != false && frame.Framing == Framing.HADES && TelemetryModem.IsUnne(config) ? Unne1bTelemetry.Describe(frame.Bytes) :
        Enumerable.Empty<(string Name, string Value)>();
}
