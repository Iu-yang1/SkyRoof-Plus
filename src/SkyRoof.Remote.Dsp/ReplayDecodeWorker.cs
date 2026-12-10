using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using MathNet.Numerics;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

/// <summary>Single-consumer DSP worker. Range coordinates refer to source complex samples.</summary>
internal sealed class ReplayDecodeWorker : IAsyncDisposable
{
    private readonly IReplayIqSource _reader;
    private readonly ReplayDecodeOptions _options;
    private readonly ReplayIdentity _identity;
    private readonly ReplayOutput _output;
    private readonly int _rate;
    private readonly long _first, _end, _origin;
    private readonly ReplayChannelizer? _channelizer;
    private readonly ReplayFrequencyMixer? _mixer;
    private readonly TelemetryModem _modem;
    private readonly float[] _input;
    private readonly ReplaySpectrumTap? _spectrum;
    private long _consumed;
    private bool _publish = true;
    private ExceptionDispatchInfo? _outputFailure;

    internal ReplayDecodeWorker(IReplayIqSource reader, ReplayDecodeOptions options, ReplayIdentity identity,
        TelemetryRxConfiguration profile, ReplayOutput output)
    {
        _reader = reader;
        _options = options;
        _identity = identity;
        _output = output;
        _rate = reader.Format.SampleRate;
        _first = options.FirstSample;
        _end = options.EndSample ?? reader.SampleCount;
        if (_first < 0 || _end <= _first || _end > reader.SampleCount ||
            !double.IsFinite(options.PreRollSeconds) || options.PreRollSeconds < 0 ||
            options.BlockSamples is < 1 or > 4096 || !double.IsFinite(options.OffsetHz))
            throw new ArgumentException("Invalid replay range or tuning.");
        _origin = _first - (long)Math.Min(_first, options.PreRollSeconds * _rate);
        var track = options.FrequencyTrack is { Count: > 0 } points ? new ReplayFrequencyTrack(points) : null;
        double maximumOffset = Math.Abs(options.OffsetHz) + (track?.MaximumAbsoluteOffsetHz ?? 0);
        double bandwidth = options.BandwidthHz ?? Math.Min(36000, 0.8 * (_rate - 2 * maximumOffset));
        if (maximumOffset + bandwidth / 2 >= _rate / 2.0)
            throw new ArgumentException("Frequency trajectory leaves the recorded passband.");
        if (track is not null) _mixer = new(track, _rate, _origin, options.OffsetHz);
        double staticOffset = track is null ? options.OffsetHz : 0;
        _channelizer = _rate == IqChannelizer.OutputRate && staticOffset == 0 && options.BandwidthHz is null && track is null
            ? null : new ReplayChannelizer(_rate, staticOffset, bandwidth);
        _reader.Seek(_origin);
        _consumed = _origin;
        _input = new float[options.BlockSamples * 2];
        _modem = new TelemetryModem(profile, OnFrame, OnProduct, offlineReplay: true,
            softBurst: output.SoftBurst is null ? null : (seconds, soft) =>
                output.SoftBurst(new(_origin / (double)_rate + seconds - Delay, (float[])soft.Clone())));
        if (output.Spectrum is { } publish) _spectrum = new ReplaySpectrumTap(_rate, publish);
    }

    private double Delay => _channelizer?.GroupDelaySeconds ?? 0;

    private void Emit(Action action)
    {
        if (_outputFailure is not null) return;
        // SkyTlm catches handler exceptions. Rethrow sink failures at the worker boundary.
        try { action(); }
        catch (Exception error) { _outputFailure = ExceptionDispatchInfo.Capture(error); }
    }

    private void OnFrame(Frame value, bool inner)
    {
        if (!_publish) return;
        double? position = double.IsFinite(value.TimeSeconds) && value.TimeSeconds >= 0
            ? _origin / (double)_rate + value.TimeSeconds - Delay : null;
        if (position is double seconds && ((_first > 0 && seconds < _first / (double)_rate) ||
            seconds >= _end / (double)_rate)) return;
        if (position is < 0) position = null;
        if (position is null && _consumed <= _first) return;
        Emit(() => _output.Frame(new(_identity, value, inner, _consumed, DateTimeOffset.UtcNow, position)));
    }

    private void OnProduct(TelemetryMediaProduct value)
    {
        if (!_publish || _consumed <= _first) return;
        double? start = value.StartSeconds is double time && double.IsFinite(time)
            ? Math.Max(0, _origin / (double)_rate + time - Delay) : null;
        bool usesContext = _origin < _first && (start is null || start < _first / (double)_rate);
        Emit(() => _output.Product(new(_identity, value, _consumed, DateTimeOffset.UtcNow, start, usesContext)));
    }

    internal async Task ProcessAsync(Func<double, CancellationToken, Task>? beforeBlock, CancellationToken token)
    {
        while (_reader.Position < _end)
        {
            await WaitAsync(beforeBlock, token).ConfigureAwait(false);
            long boundary = _reader.Position < _first ? _first : _end;
            int length = (int)Math.Min(_input.Length / 2, boundary - _reader.Position);
            int count = Read(length);
            if (count == 0) throw new EndOfStreamException("Recording ended before selected sample range.");
            _consumed = _reader.Position;
            if (_consumed > _first) _spectrum?.Push(_input.AsSpan(0, count * 2), _consumed - count);
            Push(count);
            _output.Progress?.Invoke(Math.Max(_first, _consumed), _end);
        }
        await WaitAsync(beforeBlock, token).ConfigureAwait(false);
        Drain(token);
        _modem.Flush();
        _outputFailure?.Throw();
    }

    private async Task WaitAsync(Func<double, CancellationToken, Task>? beforeBlock, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (beforeBlock is not null)
            await beforeBlock(Math.Max(0, _reader.Position - _first) / (double)_rate, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private void Drain(CancellationToken token)
    {
        if (_channelizer is null || _end <= _origin) return;
        Array.Clear(_input);
        long padding = (long)Math.Ceiling(Delay * _rate);
        while (padding > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(_input.Length / 2, padding);
            Push(count);
            padding -= count;
        }
    }

    private int Read(int count) => _reader.Read(_input.AsSpan(0, count * 2));

    private void Push(int count)
    {
        var samples = _input.AsSpan(0, count * 2);
        if (_options.Conjugate)
            for (int i = 1; i < samples.Length; i += 2) samples[i] = -samples[i];
        _mixer?.Process(samples);
        ReadOnlySpan<float> output = _channelizer is null ? samples : _channelizer.Process(samples);
        _modem.PushIq(MemoryMarshal.Cast<float, Complex32>(output));
        _outputFailure?.Throw();
    }

    public async ValueTask DisposeAsync()
    {
        _publish = false;
        try { _modem.Dispose(); }
        finally { if (_spectrum is not null) await _spectrum.DisposeAsync().ConfigureAwait(false); }
    }
}
