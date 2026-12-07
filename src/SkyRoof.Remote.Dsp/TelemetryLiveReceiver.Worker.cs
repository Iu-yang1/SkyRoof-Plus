using System.Buffers.Binary;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Dsp;

public sealed partial class TelemetryLiveReceiver
{
    private async Task RunAsync()
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync())
            {
                if (work is Configure configure)
                {
                    try { await ApplyAsync(configure); }
                    catch (Exception error) { configure.Reply.TrySetException(error); }
                }
                else if (work is FinishIq finish)
                {
                    await FinishIqAsync(finish);
                }
                else if (work is KissInput kiss)
                {
                    if (_enabled && _config.NoradId == 68796 && kiss.Version == _configurationVersion)
                        Publish(new { state = "arica2-kiss-request", utc = kiss.Utc, config = _config, hex = Convert.ToHexString(kiss.Payload) });
                }
                else if (work is Input input && _modem is not null && input.ConfigurationVersion == _configurationVersion && input.Iq == _iqEnabled)
                {
                    try { Process(input.Frame, input.Iq); }
                    catch (Exception error)
                    {
                        _enabled = false;
                        _modem?.Dispose();
                        _modem = null;
                        Publish(new { state = "error", config = _config, error = error.Message });
                    }
                }
            }
            _modem?.Flush();
        }
        finally { _modem?.Dispose(); }
    }

    private async Task ApplyAsync(Configure work)
    {
        if (CanUpdateSstvInPlace(work.Config) && _modem is { } current)
        {
            current.UpdateSstv(work.Config);
            _config = work.Config;
            Publish(new { state = "receiving", config = _config, generation = _generation, outputs = OutputStatus() });
            work.Reply.TrySetResult(_config.Clone());
            return;
        }
        // Build first so an invalid profile cannot tear down a working receiver.
        var next = work.Config.Enabled ? new TelemetryModem(work.Config, FrameDecoded, MediaDecoded, Publish) : null;
        try
        {
            _modem?.Flush();
            _modem?.Dispose();
        }
        catch { next?.Dispose(); throw; }
        await _archive.FlushAsync();
        ApplyKiss(work.Config.KissPort);
        _modem = next;
        _config = work.Config;
        Interlocked.Increment(ref _configurationVersion);
        ++_generation;
        _epoch = 0;
        _next = 0;
        _iqEnabled = work.Config.Input == "iq-cf32";
        _enabled = _modem is not null;
        Publish(new { state = _enabled ? "receiving" : "disabled", config = _config,
            generation = _generation, outputs = OutputStatus(), droppedBlocks = Interlocked.Read(ref _dropped) });
        work.Reply.TrySetResult(_config.Clone());
    }

    private bool CanUpdateSstvInPlace(TelemetryRxConfiguration next)
    {
        if (!_config.Enabled || !next.Enabled || !_config.SstvOnly || !next.SstvOnly ||
            _config.Input == "iq-cf32" || next.Input == "iq-cf32") return false;
        var prior = _config.Clone();
        prior.SstvAfShiftHz = next.SstvAfShiftHz;
        if (next.HasSstvAfc) prior.SstvAfc = next.SstvAfc; else prior.ClearSstvAfc();
        prior.SstvManualMode = next.SstvManualMode;
        prior.SstvClockPpm = next.SstvClockPpm;
        prior.SstvAutoSlant = next.SstvAutoSlant;
        prior.SstvAutoResync = next.SstvAutoResync;
        prior.SstvAutoStartSync = next.SstvAutoStartSync;
        prior.SstvAutoRestart = next.SstvAutoRestart;
        prior.SstvAutoStop = next.SstvAutoStop;
        prior.SstvManagedNative = next.SstvManagedNative;
        prior.SstvSaveAudio = next.SstvSaveAudio;
        return prior.Equals(next);
    }

    private void Process(SignalFrame frame, bool iq)
    {
        if (frame.SampleRate != 48000 || frame.Payload.Length != frame.SampleCount * (iq ? 8 : _channels * 2))
            throw new InvalidDataException("Incorrect telemetry PCM geometry.");
        if (_epoch != frame.StreamEpoch || _next != frame.FirstSampleIndex)
        {
            if (_epoch != 0)
            {
                _modem?.Dispose();
                _modem = new TelemetryModem(_config, FrameDecoded, MediaDecoded, Publish);
                ++_generation;
                Publish(new { state = "discontinuity", config = _config, generation = _generation,
                    droppedBlocks = Interlocked.Read(ref _dropped) });
            }
            _epoch = frame.StreamEpoch;
        }
        _next = frame.FirstSampleIndex + (ulong)frame.SampleCount;
        if (iq)
        {
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, MathNet.Numerics.Complex32>(frame.Payload.AsSpan());
            (_modem ?? throw new InvalidOperationException("IQ modem stopped.")).PushIq(samples);
            return;
        }
        var pcm = new float[frame.SampleCount];
        for (int i = 0; i < pcm.Length; i++)
        {
            int offset = i * _channels * 2;
            int value = BinaryPrimitives.ReadInt16LittleEndian(frame.Payload.AsSpan(offset));
            if (_channels == 2) value += BinaryPrimitives.ReadInt16LittleEndian(frame.Payload.AsSpan(offset + 2));
            pcm[i] = value / (32768f * _channels);
        }
        (_modem ?? throw new InvalidOperationException("Telemetry receiver stopped during PCM processing.")).Push(pcm, DateTime.UtcNow - System.Diagnostics.Stopwatch.GetElapsedTime(frame.MonotonicTimestampTicks));
    }
}
