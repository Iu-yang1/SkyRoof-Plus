using System.Runtime.InteropServices;
using Serilog;
using VE3NEA;

namespace SkyRoof;

public partial class Ft4Sender
{
    internal StationRuntimeState? NativeRuntime { get; set; }
    internal bool NativeRunning => NativeRuntime is not null || NativeBusy;
    internal bool NativeBusy => nativeTask is { IsCompleted: false };
    internal long NativeRunId { get; private set; }
    internal EncodedReference? NativeEncoded { get; private set; }
    internal long NativeSlotNumber { get; private set; }
    internal bool NativeTransmissionCompleted { get; private set; }
    internal Func<int, CancellationToken, Task>? NativePrepareXit { get; set; }
    internal event Action<Exception>? NativeFailed;
    private CancellationTokenSource? nativeCancel;
    private Task? nativeTask;

    private void StartNativeWorker(SenderMode mode)
    {
        Stopping = false;
        var cancel = new CancellationTokenSource();
        nativeCancel = cancel;
        var runtime = NativeRuntime ?? throw new InvalidOperationException("Native Icom runtime unavailable.");
        nativeTask = Task.Run(() => RunNativeAsync(runtime, mode, cancel.Token));
    }

    private void CancelNativeWorker()
    {
        var cancel = nativeCancel;
        nativeCancel = null;
        if (cancel is null) return;
        cancel.Cancel();
        var task = nativeTask ?? Task.CompletedTask;
        _ = task.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
    }

    private async Task RunNativeAsync(StationRuntimeState runtime, SenderMode mode, CancellationToken token)
    {
        try
        {
            if (mode == SenderMode.Tuning)
                await RunNativeTransmissionAsync(runtime, DateTime.UtcNow.AddSeconds(2.5), true, token);
            else
                while (!token.IsCancellationRequested)
                {
                    SenderPhase = SendingStage.Idle;
                    var start = NextNativeSlot(DateTime.UtcNow, TxOdd);
                    await WaitUntilAsync(start.AddMilliseconds(PttOnMargin).AddSeconds(-2.5), token);
                    if (!MatchesNativeSlot(start.Ticks / TimeSpan.FromMilliseconds(7500).Ticks, TxOdd))
                        continue;
                    await RunNativeTransmissionAsync(runtime, start.AddMilliseconds(PttOnMargin), false, token);
                }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Log.Error(error, "Native Icom FT4 TX stopped");
            NativeFailed?.Invoke(error);
        }
        finally
        {
            SenderPhase = SendingStage.Idle;
        }
    }

    internal static bool MatchesNativeSlot(long slot, bool odd) => (slot & 1) == (odd ? 1 : 0);

    internal static DateTime NextNativeSlot(DateTime now, bool odd)
    {
        long period = TimeSpan.FromMilliseconds(7500).Ticks;
        long slot = now.Ticks / period;
        if ((slot & 1) != (odd ? 1 : 0)) slot++;
        var start = new DateTime(slot * period, DateTimeKind.Utc);
        if (start.AddMilliseconds(PttOnMargin) - now < TimeSpan.FromSeconds(2.5))
            start = start.AddSeconds(15);
        return start;
    }

    private IcomNativeWaveform ReserveNativeAudio(StationRuntimeState runtime, bool tune)
    {
        var capture = runtime.DirectLanMediaOwner?.Capture ??
            throw new IOException("Start authenticated Icom LAN/WLAN audio first.");
        if (tune)
            return capture.ReserveDigitalTone(() => (TxAudioFrequency - XitOffset, Soundcard.Volume));
        short[] pcm = new short[WaveformSampleCount];
        lock (lockObj)
        {
            NativeEncoded = LastEncoded;
            float gain = Soundcard.Volume;
            int index = 0;
            foreach (float sample in Waveform)
                pcm[index++] = (short)Math.Clamp(Math.Round(sample * gain * 32767), -32768, 32767);
        }
        return capture.ReserveDigitalWaveform(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray());
    }

    private async Task RunNativeTransmissionAsync(StationRuntimeState runtime, DateTime target, bool tune, CancellationToken token)
    {
        var radio = runtime.CatControl.Tx ?? throw new IOException("Native FT4 requires an active TX CAT engine.");
        using var waveform = ReserveNativeAudio(runtime, tune);
        bool keyed = false, notified = false, xitPrepared = false;
        NativeTransmissionCompleted = false;
        NativeSlotNumber = target.AddMilliseconds(-PttOnMargin).Ticks / TimeSpan.FromMilliseconds(7500).Ticks;
        Slot.Utc = target.AddMilliseconds(-PttOnMargin);
        bool SlotChanged() => !tune && !MatchesNativeSlot(NativeSlotNumber, TxOdd);
        SenderPhase = SendingStage.Scheduled;
        try
        {
            int xit = tune ? XitOffset : NativeEncoded is { } encoded ? encoded.LogicalAudioHz - encoded.ActualAudioHz : XitOffset;
            if (NativePrepareXit is { } prepare)
            {
                xitPrepared = true;
                await prepare(xit, token);
            }
            token.ThrowIfCancellationRequested();
            if (SlotChanged()) return;
            var requested = DateTime.UtcNow;
            if (runtime.CwTransmit?.TxCatWritesFrozen == true || !radio.TryBeginTimedAudioPtt())
                throw new IOException("The TX CAT engine is already owned by another transmitter.");
            keyed = true;
            while (!ConfirmedNativePtt(radio, requested))
            {
                token.ThrowIfCancellationRequested();
                if (SlotChanged()) return;
                if (DateTime.UtcNow >= target) throw new TimeoutException("FT4 PTT confirmation missed the slot.");
                await Task.Delay(10, token);
            }
            await WaitUntilAsync(target, token);
            if (SlotChanged()) return;
            if (DateTime.UtcNow - target > TimeSpan.FromMilliseconds(80) || !ConfirmedNativePtt(radio, requested))
                throw new TimeoutException("FT4 AF start missed deadline or PTT was lost.");
            waveform.Start();
            SenderPhase = SendingStage.Sending;
            BeginTransmit(ref notified);
            while (!waveform.Completion.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                if (SlotChanged())
                {
                    ChangedDuringSlot = NativeSlotNumber;
                    return;
                }
                if (!ConfirmedNativePtt(radio, requested))
                    throw new IOException("FT4 transmit lost PTT readback.");
                if (!tune && DateTime.UtcNow > target.AddSeconds(Ft4Slot.TxLengthSeconds + 2))
                    throw new TimeoutException("FT4 audio output timed out.");
                await Task.Delay(10, token);
            }
            if (await waveform.Completion is Exception failure) throw failure;
            await Task.Delay(PttOffMargin, token);
            NativeTransmissionCompleted = true;
        }
        catch
        {
            if (!tune) ChangedDuringSlot = NativeSlotNumber;
            throw;
        }
        finally
        {
            waveform.Stop();
            try
            {
                if (keyed) await ReleaseNativePttAsync(radio);
            }
            catch
            {
                NativeTransmissionCompleted = false;
                if (!tune) ChangedDuringSlot = NativeSlotNumber;
                throw;
            }
            finally
            {
                try
                {
                    if (xitPrepared && NativePrepareXit is { } clear) await clear(0, CancellationToken.None);
                }
                finally
                {
                    SenderPhase = SendingStage.Idle;
                    EndTransmitNoThrow(ref notified);
                }
            }
        }
    }

    private static async Task ReleaseNativePttAsync(CatControlEngine radio)
    {
        var requested = DateTime.UtcNow;
        radio.EndTimedAudioPtt();
        for (int attempt = 0; attempt < 25; attempt++)
        {
            if (!radio.Ptt && !radio.PttMayBeOwnedByApplication &&
                radio.LastPttOffHardwareReadbackUtc >= requested)
                return;
            await Task.Delay(200);
        }
        throw new IOException("FT4 PTT OFF not confirmed; inspect the radio immediately.");
    }

    private static bool ConfirmedNativePtt(CatControlEngine radio, DateTime requested) =>
        radio.Ptt && radio.PttMayBeOwnedByApplication &&
        radio.LastPttOnHardwareReadbackUtc >= requested &&
        DateTime.UtcNow - radio.LastPttOnHardwareReadbackUtc < TimeSpan.FromMilliseconds(1500);

    internal static async Task WaitUntilAsync(DateTime utc, CancellationToken token)
    {
        while (DateTime.UtcNow < utc)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(5, token);
        }
        token.ThrowIfCancellationRequested();
    }
}
