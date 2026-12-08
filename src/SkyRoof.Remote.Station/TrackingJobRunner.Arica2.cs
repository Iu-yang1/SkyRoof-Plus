using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    // Reuse the existing tracking job and Device waveform lease. Holding the
    // tracking gate binds this short transaction to the active satellite and
    // prevents a concurrent target change from retuning the RF carrier.
    internal async Task<TimedTxReceipt> SendArica2WaveformAsync(string expectedJob,
        byte[] payload, Arica2MissionConfiguration options, DateTimeOffset windowEnd,
        string principal, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (_request is null || !_status.Running || _status.JobId != expectedJob)
                throw new InvalidOperationException("ARICA-2 tracking job has stopped or changed.");
            var request = _request.Tracking.Clone();
            request.UtcUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var predicted = tracking.Calculate(request);
            ComposeAfc(predicted);
            if (predicted.NoradNumber != 68796 || predicted.ElevationDegrees < request.ElevationMaskDegrees)
                throw new InvalidOperationException("ARICA-2 is not the current above-mask target.");

            const long nominal = 436830000;
            const double c = 299792458;
            long rx = predicted.RxHz > 0 ? predicted.RxHz :
                (long)Math.Round(nominal * (1 - predicted.RangeRateMetresPerSecond / c));
            long tx = predicted.TxHz > 0 ? predicted.TxHz :
                (long)Math.Round(nominal / (1 - predicted.RangeRateMetresPerSecond / c));

            if (options.ExternalKiss)
                return await SendArica2ExternalAsync(expectedJob, payload, rx, tx, windowEnd, token);

            var symbols = Arica2G3ruh.Encode(payload, options.PreambleFlags, options.TailFlags);
            var pcm = Arica2Waveform.CreateBaseband(symbols,
                new Arica2WaveformOptions(48000, options.Bt, 1200, options.Amplitude, options.Invert));
            var bytes = new byte[pcm.Length * 2];
            for (int i = 0; i < pcm.Length; i++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i, 2),
                    (short)Math.Round(Math.Clamp(pcm[i], -1f, 1f) * short.MaxValue));

            // Native immediate waveform uses a 3-second seal/arm lead; the
            // local WASAPI route uses a shorter pre-key delay. Reserve the
            // longer lead and tail rather than starting near the window end.
            var latestStart = windowEnd - TimeSpan.FromSeconds(4 + pcm.Length / 48000d);
            if (DateTimeOffset.UtcNow >= latestStart)
                throw new TimeoutException("Not enough receive-window time for the Station waveform.");
            var radio = await device.Cat.ReadbackAsync(new(), deadline: latestStart.UtcDateTime,
                cancellationToken: token);
            if (radio.ActualPtt || radio.ActiveTransactionId.Length != 0)
                throw new InvalidOperationException("The radio is already transmitting.");
            if (radio.TxMode is not ("FM" or "FM-D"))
                throw new InvalidOperationException("Select the radio's flat FM data path before ARICA-2 transmission.");
            if (DateTimeOffset.UtcNow >= latestStart)
                throw new TimeoutException("Receive window elapsed during CAT readback.");

            var job = new TimedTxRequest
            {
                JobId = Guid.NewGuid().ToString("N"), SessionId = "arica2:" + expectedJob,
                AuthorizedPrincipal = principal, FrequencyHz = tx, Mode = radio.TxMode,
                StartWhenReady = true, Pcm16 = ByteString.CopyFrom(bytes),
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                RestoreRxFrequencyHz = rx
            };
            try
            {
                return await device.Cat.RunTimedTxAsync(job, deadline: windowEnd.UtcDateTime, cancellationToken: token);
            }
            finally
            {
                // Device performs the normal PTT-off/restore atomically. If
                // the call fails before ownership was acquired, restore only
                // when an independent readback proves the radio is idle.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var current = await device.Cat.ReadbackAsync(new(), cancellationToken: cleanup.Token);
                if (!current.ActualPtt && current.ActiveTransactionId.Length == 0 && !current.SupportsDuplexFrequencies)
                {
                    request.UtcUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var fresh = tracking.Calculate(request);
                    ComposeAfc(fresh);
                    await device.Cat.ExecuteAsync(new DeviceCommand
                    {
                        Operation = DeviceOperation.DeviceTrackFrequencies, FrequencyHz = fresh.RxHz > 0 ? fresh.RxHz : rx,
                        HalfDuplexRxTracking = true, RequireRx = true
                    }, cancellationToken: cleanup.Token);
                }
                _nextTick = 0;
            }
        }
        finally { _gate.Release(); }
    }

    // The external modem supplies audio only; its own PTT/VOX must be disabled.
    // Station's existing digital lease is the sole owner of RF keying. KISS has
    // no transmission receipt; do not label a successful write as measured RF.
    private async Task<TimedTxReceipt> SendArica2ExternalAsync(string jobId, byte[] payload,
        long rx, long tx, DateTimeOffset end, CancellationToken token)
    {
        string host = Environment.GetEnvironmentVariable("SKYROOF_ARICA2_TNC_HOST") ?? "127.0.0.1";
        int port = int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_ARICA2_TNC_PORT"), out int p) ? p : 8101;
        int holdMs = int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_ARICA2_TNC_HOLD_MS"), out int h) ? h : 1500;
        int leadMs = int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_ARICA2_TNC_LEAD_MS"), out int l) ? l : 150;
        if (port is < 1 or > 65535 || holdMs <= 0 || leadMs < 0)
            throw new InvalidOperationException("Invalid external modem configuration.");
        if (end - DateTimeOffset.UtcNow <= TimeSpan.FromMilliseconds((long)leadMs + holdMs + 1000))
            throw new TimeoutException("Not enough receive-window time for external TNC.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(end - DateTimeOffset.UtcNow);
        var ct = limit.Token;
        await using var modem = new Arica2KissClient();
        await modem.ConnectAsync(host, port, ct);
        var radio = await device.Cat.ReadbackAsync(new(), deadline: end.UtcDateTime, cancellationToken: ct);
        if (radio.ActualPtt || radio.ActiveTransactionId.Length != 0 || radio.TxMode is not ("FM" or "FM-D"))
            throw new InvalidOperationException("Radio is busy or FM data mode is not selected.");
        string id = Guid.NewGuid().ToString("N");
        var command = new DeviceCommand
        {
            Operation = DeviceOperation.DeviceDigitalBegin, TransactionId = id,
            SessionId = "arica2-tnc:" + jobId, FrequencyHz = tx, Mode = radio.TxMode,
            AudioSource = "EXTERNAL"
        };
        try
        {
            if (end - DateTimeOffset.UtcNow <= TimeSpan.FromMilliseconds((long)leadMs + holdMs + 1000))
                throw new TimeoutException("External TNC window elapsed during preparation.");
            var keyed = await device.Cat.ExecuteAsync(command, deadline: end.UtcDateTime, cancellationToken: ct);
            if (!keyed.ActualPtt || keyed.ActiveTransactionId != id)
                throw new InvalidOperationException("External TNC did not acquire the Station PTT lease.");
            await Task.Delay(leadMs, ct);
            await modem.QueueAsync(payload, 0, ct);
            // Renew the existing watchdog lease while the modem plays its
            // configured TX delay, frame, and tail. No retransmission.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < holdMs)
            {
                await Task.Delay((int)Math.Min(200, Math.Max(1, holdMs - watch.ElapsedMilliseconds)), ct);
                var renewed = await device.Cat.ExecuteAsync(new DeviceCommand
                {
                    Operation = DeviceOperation.DeviceDigitalHeartbeat, TransactionId = id, SessionId = command.SessionId
                }, deadline: end.UtcDateTime, cancellationToken: ct);
                if (!renewed.ActualPtt || renewed.ActiveTransactionId != id)
                    throw new IOException("External TNC lost the PTT lease.");
            }
            return new TimedTxReceipt { JobId = id, State = "queued-unverified", PlaybackBackend = "external-kiss" };
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var released = await device.Cat.ExecuteAsync(new DeviceCommand
            {
                Operation = DeviceOperation.DeviceDigitalEnd, TransactionId = id, SessionId = command.SessionId
            }, cancellationToken: cleanup.Token);
            if (!released.ActualPtt && released.ActiveTransactionId.Length == 0 && !released.SupportsDuplexFrequencies)
                await device.Cat.ExecuteAsync(new DeviceCommand
                {
                    Operation = DeviceOperation.DeviceTrackFrequencies, FrequencyHz = rx,
                    HalfDuplexRxTracking = true, RequireRx = true
                }, cancellationToken: cleanup.Token);
            _nextTick = 0;
        }
    }
}
