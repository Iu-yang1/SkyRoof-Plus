using System.Runtime.InteropServices;
using MathNet.Numerics;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal sealed record ReplayIdentity(Guid SessionId, Guid RecordingId, Guid AttemptId,
    int NoradId, DateTimeOffset? RecordingStartUtc)
{
    public string SourceKind => "OfflineReplay";
}

internal sealed record ReplayFrame(ReplayIdentity Identity, Frame Frame, bool InnerTransport,
    long SamplesConsumed, DateTimeOffset DecodedUtc);

internal sealed record ReplayProduct(ReplayIdentity Identity, TelemetryMediaProduct Product,
    long SamplesConsumed, DateTimeOffset DecodedUtc);

/// <summary>Single attempt; caller owns reader, scheduling, and result persistence.
/// No live receiver, KISS server, radio, or live result bus is used.</summary>
internal sealed class TelemetryReplaySession
{
    private readonly TelemetryRxConfiguration _profile;
    private readonly ReplayIdentity _identity;

    public TelemetryReplaySession(TelemetryRxConfiguration profile, ReplayIdentity identity)
    {
        if (profile.NoradId != identity.NoradId) throw new ArgumentException("Replay satellite identity mismatch.");
        _profile = profile.Clone();
        _profile.Input = "iq-cf32";
        _profile.KissPort = 0;
        _profile.UploadSatnogs = false;
        _identity = identity;
    }

    public async Task DecodeAsync(ReplayIqReader reader, double offsetHz,
        Action<ReplayFrame> frame, Action<ReplayProduct> product,
        Func<CancellationToken, Task>? beforeBlock = null, Action<long, long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        int rate = reader.Format.SampleRate;
        var channelizer = rate == IqChannelizer.OutputRate && offsetHz == 0
            ? null : new IqChannelizer(rate, offsetHz);
        long consumed = reader.Position;
        using var modem = new TelemetryModem(_profile,
            (value, inner) => frame(new(_identity, value, inner, consumed, DateTimeOffset.UtcNow)),
            value => product(new(_identity, value, consumed, DateTimeOffset.UtcNow)));
        var input = new float[8192];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (beforeBlock is not null) await beforeBlock(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            int count = reader.Read(input);
            if (count == 0) break;
            consumed = reader.Position;
            Push(modem, channelizer, input, count);
            progress?.Invoke(consumed, reader.SampleCount);
        }
        cancellationToken.ThrowIfCancellationRequested();
        modem.Flush();
    }

    private static void Push(TelemetryModem modem, IqChannelizer? channelizer, float[] input, int count)
    {
        ReadOnlySpan<float> samples = input.AsSpan(0, count * 2);
        if (channelizer is not null) samples = channelizer.Process(samples);
        modem.PushIq(MemoryMarshal.Cast<float, Complex32>(samples));
    }
}
