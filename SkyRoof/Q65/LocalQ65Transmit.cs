using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Foundation.Digital;

namespace SkyRoof;

internal static class LocalQ65Transmit
{
    internal sealed record Request(Q65Geometry Geometry, string Message, float Hz, float Gain,
        string Device, bool Odd)
    {
        public long DelayMs { get; init; }
        public long MinimumSlot { get; init; }
        public Func<DateTimeOffset, double>? TxFrequency { get; init; }
        public Action<DateTimeOffset, long>? Armed { get; init; }
        public Action? PlaybackStarted { get; init; }
        public int TuneSeconds { get; init; }
    }

    public static async Task<long> SendAsync(Request request, CatControlEngine radio,
        Func<bool> competingAudio, Action<string> status, CancellationToken token)
    {
        var pcm = request.TuneSeconds > 0
            ? TunePcm(request.Hz, request.Gain, request.TuneSeconds)
            : Q65Codec.Encode(request.Geometry, request.Message, request.Hz, request.Gain, 48000);
        byte[] bytes = MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray();
        using var memory = new MemoryStream(bytes, writable: false);
        using var source = new RawSourceWaveStream(memory, new WaveFormat(48000, 16, 1));
        using var enumerator = new MMDeviceEnumerator();
        using var endpoint = enumerator.GetDevice(request.Device);
        using var player = new WasapiOut(endpoint, AudioClientShareMode.Shared, false, 100);
        player.Init(source);
        var finished = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, e) => finished.TrySetResult(e.Exception);
        var now = DateTimeOffset.UtcNow;
        long ns = (now.UtcTicks - DateTime.UnixEpoch.Ticks) * 100;
        long slot = request.TuneSeconds > 0 ? -1 : Q65SlotTiming.Select(ns, request.Geometry.Seconds,
            request.Geometry.TxStartSamples12k, request.DelayMs, request.Odd, request.MinimumSlot);
        long target = slot < 0 ? ns + 3_000_000_000L : Q65SlotTiming.Target(slot, request.Geometry.Seconds,
            request.Geometry.TxStartSamples12k, request.DelayMs);
        var utc = DateTimeOffset.UnixEpoch.AddTicks(target / 100);
        var clock = Stopwatch.StartNew();
        TimeSpan due = utc - now;
        request.Armed?.Invoke(utc, slot);
        status($"Armed: {utc:HH:mm:ss.fff} UTC (AF submission)");
        bool keyed = false;
        try
        {
            await WaitAsync(clock, due - TimeSpan.FromSeconds(2.5), token);
            // Predict at the middle of the emitted waveform, not at CAT key time.
            double? frequency = request.TxFrequency?.Invoke(utc.AddMilliseconds(request.DelayMs).AddSeconds(source.TotalTime.TotalSeconds / 2));
            var requested = DateTime.UtcNow;
            if (competingAudio() || !radio.TryBeginTimedAudioPtt(frequency))
                throw new InvalidOperationException("Radio or another audio transmitter is active.");
            keyed = true;
            while (!ConfirmedOn(radio, requested))
            {
                token.ThrowIfCancellationRequested();
                if (clock.Elapsed >= due) throw new TimeoutException("PTT confirmation missed Q65 slot.");
                await Task.Delay(20, token);
            }
            await WaitAsync(clock, due, token);
            if (clock.Elapsed - due > TimeSpan.FromMilliseconds(80) || !ConfirmedOn(radio, requested))
                throw new TimeoutException("Q65 AF start missed deadline or PTT no longer confirmed.");
            player.Play();
            request.PlaybackStarted?.Invoke();
            status(request.TuneSeconds > 0 ? "TX: tune" : "TX: sending Q65 AF");
            var deadline = due + source.TotalTime + TimeSpan.FromSeconds(3);
            while (!finished.Task.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                if (competingAudio() || !ConfirmedOn(radio, requested) || clock.Elapsed > deadline)
                    throw new IOException("Q65 transmit interrupted: PTT, audio owner or playback timeout.");
                await Task.WhenAny(finished.Task, Task.Delay(100, token));
            }
            if (await finished.Task is Exception error) throw error;
            if (source.Position < source.Length) throw new IOException("Q65 audio stopped before end of waveform.");
            await Task.Delay(200, token);
        }
        finally
        {
            try { player.Stop(); }
            finally
            {
                if (keyed)
                {
                    var requested = DateTime.UtcNow;
                    radio.EndTimedAudioPtt();
                    await VerifyOffAsync(radio, requested, status);
                }
            }
        }
        return slot;
    }

    internal static short[] TunePcm(float hz, float gain, int seconds)
    {
        var samples = new short[checked(48000 * seconds)];
        for (int n = 0; n < samples.Length; n++)
            samples[n] = (short)Math.Round(32767 * Math.Clamp(gain, 0, 1) * Math.Sin(2 * Math.PI * hz * n / 48000));
        return samples;
    }

    private static bool ConfirmedOn(CatControlEngine radio, DateTime requested) =>
        radio.Ptt && radio.PttMayBeOwnedByApplication &&
        radio.LastPttOnHardwareReadbackUtc >= requested &&
        DateTime.UtcNow - radio.LastPttOnHardwareReadbackUtc < TimeSpan.FromMilliseconds(1500);

    private static async Task VerifyOffAsync(CatControlEngine radio, DateTime requested, Action<string> status)
    {
        for (int i = 0; i < 25; i++)
        {
            if (!radio.Ptt && !radio.PttMayBeOwnedByApplication && radio.LastPttOffHardwareReadbackUtc >= requested)
            {
                status("PTT OFF confirmed.");
                return;
            }
            await Task.Delay(200);
        }
        throw new IOException("PTT OFF not confirmed; inspect radio immediately.");
    }

    private static async Task WaitAsync(Stopwatch clock, TimeSpan due, CancellationToken token)
    {
        while (clock.Elapsed < due)
        {
            token.ThrowIfCancellationRequested();
            var left = due - clock.Elapsed;
            await Task.Delay(left > TimeSpan.FromMilliseconds(20) ? TimeSpan.FromMilliseconds(10) : TimeSpan.FromMilliseconds(1), token);
        }
        token.ThrowIfCancellationRequested();
    }
}
