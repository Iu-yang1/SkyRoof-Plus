using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class Ft4AutoSession
{
    private StationFt4EchoReference? ownEcho;

    private async Task<TimedTxReceipt> TransmitAsync(Ft4QsoSequence qso, long slot)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        string message = qso.Message ?? throw new InvalidOperationException("No FT4 message.");
        ownEcho = null;
        var waveform = await Radio.EncodeFt4Async(new Ft4EncodeRequest
        {
            Message = message,
            AudioHz = Request.AudioHz, Gain = Request.Gain
        }, lifetime.Token);
        if (waveform.SampleRate != 48000) throw new InvalidDataException("Invalid FT4 waveform sample rate.");
        long target = AutoQsoRadio.Ft4Target(slot);
        var plan = Request.TrackingJobId.Length == 0 ? new StationFt4Plan(Request.FrequencyHz, "USB-D", null) :
            await Radio.PrepareFt4Async(Request.TrackingJobId, slot, target, message, Request.AudioHz, lifetime.Token);
        if (target - NowNs < 1_000_000_000)
            throw new InvalidOperationException("FT4 encode or transport missed the target slot; no replay.");
        var tx = new TimedTxRequest
        {
            JobId = Guid.NewGuid().ToString("N"), SessionId = "ft4-auto:" + Job.Id,
            AuthorizedPrincipal = Request.Owner,
            FrequencyHz = plan.FrequencyHz, Mode = plan.Mode, TargetUtcNanoseconds = target,
            Pcm16 = waveform.Pcm16, Sha256 = waveform.Sha256
        };
        try
        {
            var receipt = await Radio.RunTimedTxAsync(tx, lifetime.Token);
            if (receipt.State == "completed") ownEcho = plan.Echo;
            return receipt;
        }
        finally { lifetime.Cancel(); }
    }

}
