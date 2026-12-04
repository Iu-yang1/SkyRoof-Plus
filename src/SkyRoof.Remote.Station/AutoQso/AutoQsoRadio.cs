using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class AutoQsoRadio(DspControlForwarder dsp, DeviceControlForwarder device, TrackingJobRunner tracking)
{
    internal Task<NativeDigitalWaveform> EncodeNativeAsync(NativeDigitalEncodeRequest request, CancellationToken token) =>
        dsp.Client.EncodeNativeDigitalAsync(request, deadline: DateTime.UtcNow.AddSeconds(45), cancellationToken: token).ResponseAsync;

    internal Task<NativeDigitalRxConfiguration> ConfigureNativeAsync(NativeDigitalRxConfiguration request, CancellationToken token) =>
        dsp.Client.ConfigureNativeDigitalAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;

    internal Task<EncodedWaveform> EncodeFt4Async(Ft4EncodeRequest request, CancellationToken token) =>
        dsp.Client.EncodeFt4Async(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;

    internal Task<Q65EncodedWaveform> EncodeQ65Async(Q65EncodeRequest request, CancellationToken token) =>
        dsp.Client.EncodeQ65Async(request, deadline: DateTime.UtcNow.AddSeconds(35), cancellationToken: token).ResponseAsync;

    internal Task<Q65RxConfiguration> ConfigureQ65Async(Q65RxConfiguration request, CancellationToken token) =>
        dsp.Client.ConfigureQ65Async(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;

    internal Task<TimedTxReceipt> RunTimedTxAsync(TimedTxRequest request, CancellationToken token)
    {
        var target = DateTime.UnixEpoch.AddTicks(request.TargetUtcNanoseconds / 100);
        var duration = TimeSpan.FromSeconds(request.Pcm16.Length / 96000.0);
        return device.Cat.RunTimedTxAsync(request, deadline: target.Add(duration).AddSeconds(15), cancellationToken: token).ResponseAsync;
    }

    internal Task<StationFt4Plan> PrepareFt4Async(string jobId, long slot, long target, string message, double audio, CancellationToken ct) =>
        tracking.PrepareFt4Async(jobId, slot, target, message, audio, ct);

    internal Task ApplyFt4EchoAsync(StationFt4EchoReference reference, double audio, CancellationToken ct) =>
        tracking.ApplyFt4EchoAsync(reference, audio, ct);

    internal static long Ft4Target(long slot)
    {
        long delay = long.TryParse(Environment.GetEnvironmentVariable("SKYROOF_FT4_TX_DELAY_MS"), out long ms) ? ms : 0;
        return checked(slot * 7_500_000_000L + 150_000_000 - delay * 1_000_000);
    }

    internal async Task<long> ResolveFrequencyAsync(string jobId, long manualHz, long target, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return manualHz;
        var prediction = await tracking.PredictAtAsync(new TrackingJobPredictionRequest
        { JobId = jobId, UtcUnixMilliseconds = target / 1_000_000 }, token);
        if (prediction.TxHz <= 0 || prediction.CelestialTarget != "MOON")
            throw new InvalidOperationException("Selected Moon job produced no uplink.");
        return prediction.TxHz;
    }
}
