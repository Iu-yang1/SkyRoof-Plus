using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class NativeAutoTransmitter(AutoQsoJob job, AutoQsoStart request, AutoQsoRadio radio)
{
    internal static long NowNs => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100;
    internal int Seconds => request.NativePeriodSeconds;
    private long DelayMs => long.TryParse(Environment.GetEnvironmentVariable("SKYROOF_" + request.Mode + "_TX_DELAY_MS"), out long value) ? value : 0;
    private int Start12k => request.Mode switch { "FT8" => 6000, "WSPR" => 12000, _ => 0 };
    internal long Target(long slot) => checked(slot * Seconds * 1_000_000_000L + Start12k * 1_000_000_000L / 12000 - DelayMs * 1_000_000);
    internal long NextSlot()
    {
        long target = NativeDigitalSlotTiming.Next(NowNs, Seconds, Start12k, DelayMs, request.Odd);
        return (target - Target(0)) / (Seconds * 1_000_000_000L);
    }

    internal async Task<NativeDigitalWaveform> EncodeAsync(string message)
    {
        job.EnsureAuthorized();
        var encoded = await radio.EncodeNativeAsync(new NativeDigitalEncodeRequest
        {
            Mode = request.Mode, Message = message, AudioHz = request.AudioHz,
            Gain = request.Gain, PeriodSeconds = Seconds
        }, job.Token);
        if (encoded.SlotSeconds != Seconds || encoded.TxStartSamples12K != Start12k ||
            encoded.Waveform is null || encoded.Waveform.SampleRate != 48000)
            throw new InvalidDataException("Native TX geometry changed.");
        return encoded;
    }

    internal async Task SendAsync(NativeDigitalWaveform encoded, long slot)
    {
        job.EnsureAuthorized();
        long target = Target(slot);
        if (target - NowNs < 1_000_000_000L)
            throw new InvalidOperationException("Native TX deadline missed; no late transmission.");
        // Wait until shortly before arming. Detached jobs do not reserve the radio
        // for the whole beacon interval and cancellation remains effective.
        while (target - NowNs > 3_000_000_000L)
        {
            job.EnsureAuthorized();
            await Task.Delay(200, job.Token);
        }
        var tx = new TimedTxRequest
        {
            JobId = Guid.NewGuid().ToString("N"), SessionId = "native-auto:" + job.Id,
            AuthorizedPrincipal = request.Owner, FrequencyHz = request.FrequencyHz, Mode = "USB-D",
            TargetUtcNanoseconds = target, Pcm16 = encoded.Waveform.Pcm16, Sha256 = encoded.Waveform.Sha256
        };
        var receipt = await radio.RunTimedTxAsync(tx, job.Token);
        if (receipt.State != "completed") throw new InvalidOperationException("Native timed TX stopped: " + receipt.State);
    }
}
