using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private async Task<(string Description, bool Changed)> BeginAsync(
        DeviceCommand command, bool digital, CancellationToken token, Func<CancellationToken, Task>? beforeAssert = null)
    {
        RequireTransaction(command);
        if (_cwActive is not null)
        {
            if (digital) return ("digital-busy", false);
            await StopCwLockedAsync(_cwActive);
        }
        if (_owner?.TransactionId == command.TransactionId &&
            _owner.SessionId == command.SessionId && _owner.Digital == digital)
            return ("duplicate", false);
        if (digital && (_digitalPaused || _owner is not null)) return ("digital-busy", false);

        if (!digital && _localWaveform is not null && _owner is { } localOwner && localOwner.TransactionId == _timedTransaction)
        {
            var release = new DeviceCommand { TransactionId = localOwner.TransactionId, SessionId = localOwner.SessionId };
            if ((await EndAsync(release, true, token)).Changed) ++_revision;
            _digitalPaused = true;
        }

        var requestedHz = command.FrequencyHz > 0 ? command.FrequencyHz : _txHz;
        var requestedMode = command.Mode.Length > 0 ? command.Mode : _txMode;
        var requestedSource = command.AudioSource.Length > 0 ? command.AudioSource
            : _owner?.AudioSource ?? "LAN";
        if (requestedHz <= 0) requestedHz = await cat.ReadTxFrequencyAsync(token);
        if (requestedMode.Length == 0 && cat is NativeIcomCatBackend)
            requestedMode = await cat.ReadModeAsync(true, token);
        var existing = _owner;
        var same = existing is not null && existing.FrequencyHz == requestedHz &&
            existing.Mode == requestedMode && existing.AudioSource == requestedSource;
        var transmitting = await cat.ReadPttAsync(token);
        if (existing is null && transmitting)
            throw new InvalidOperationException("PTT is asserted by an external controller.");
        if (digital && existing is not null) return ("digital-busy", false);
        if (!digital && existing?.Digital == true) _digitalPaused = true;

        if (existing is not null && same && transmitting)
        {
            journal.Save(command.TransactionId, command.SessionId);
            _owner = new DeviceOwner(command.TransactionId, command.SessionId, digital,
                requestedHz, requestedMode, requestedSource, ++_epoch);
            _lastManualBeat = System.Diagnostics.Stopwatch.GetTimestamp();
            return ("source-takeover-no-rf-transition", true);
        }

        // When an existing transmission changes hardware configuration, first
        // release the currently owned RF transaction, then reapply CAT settings.
        if (existing is not null && transmitting)
        {
            await cat.SetPttAsync(false, token);
            if (await cat.ReadPttAsync(token))
                throw new IOException("PTT remained ON after explicit release.");
            _owner = null;
        }
        if (requestedHz != _txHz)
        {
            await cat.SetTxFrequencyAsync(requestedHz, token);
            _txHz = requestedHz;
        }
        if (requestedMode.Length > 0 && requestedMode != _txMode)
        {
            await cat.SetTxModeAsync(requestedMode, token);
            _txMode = requestedMode;
        }
        if (cat is NativeIcomCatBackend native && native.Tx is not null &&
            requestedSource.Equals("LAN", StringComparison.OrdinalIgnoreCase))
            await native.PrepareLanModulationAsync(token);
        await ReassertCtcssAsync(requestedMode, token);
        if (beforeAssert is not null) await beforeAssert(token);
        journal.Save(command.TransactionId, command.SessionId);
        await cat.SetPttAsync(true, token);
        // Native CI-V SetPttAsync already performs correlated physical-state readback.
        // Other backends retain the explicit confirmation; avoid a redundant native round trip.
        if (cat is not NativeIcomCatBackend && !await cat.ReadPttAsync(token))
            throw new IOException("PTT assertion not confirmed by CAT readback.");
        _owner = new DeviceOwner(command.TransactionId, command.SessionId, digital,
            requestedHz, requestedMode, requestedSource, ++_epoch);
        _lastManualBeat = System.Diagnostics.Stopwatch.GetTimestamp();
        return (existing is null ? "ptt-asserted" : "rf-reconfigured", true);
    }

    private async Task<(string Description, bool Changed)> EndAsync(
        DeviceCommand command, bool digital, CancellationToken token)
    {
        RequireTransaction(command);
        var current = _owner;
        if (current is null || current.TransactionId != command.TransactionId ||
            current.SessionId != command.SessionId || current.Digital != digital)
            return ("stale-release-ignored", false);
        var audioError = StopLocalWaveformLocked();
        if (await cat.ReadPttAsync(token))
        {
            await cat.SetPttAsync(false, token);
            if (await cat.ReadPttAsync(token))
                throw new IOException("PTT remained ON after release.");
        }
        journal.Clear();
        _owner = null;
        ++_epoch;
        if (audioError is not null) throw new IOException("Local audio stop failed; PTT released.", audioError);
        return ("ptt-released", true);
    }

    private (string Description, bool Changed) RenewExternalLease(DeviceCommand command, bool digital)
    {
        RequireTransaction(command);
        if (_owner is { } active && active.Digital == digital &&
            _timedTransaction != active.TransactionId &&
            active.TransactionId == command.TransactionId &&
            active.SessionId == command.SessionId)
        {
            _lastManualBeat = System.Diagnostics.Stopwatch.GetTimestamp();
            return (digital ? "digital-ptt-lease-renewed" : "manual-ptt-lease-renewed", false);
        }
        return ("stale-ptt-heartbeat-ignored", false);
    }

    private (string Description, bool Changed) ResumeDigital()
    {
        var wasPaused = _digitalPaused;
        _digitalPaused = false;
        return ("digital-automation-enabled", wasPaused);
    }

    private async Task<(string Description, bool Changed)> ReleaseSessionAsync(
        string sessionId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("Session ID is required.");
        if (_cwActive is { } cw && cw.SessionId == sessionId)
        {
            await StopCwLockedAsync(cw);
            return ("cw-session-released", true);
        }
        if (_owner is not { } active || active.SessionId != sessionId ||
            _timedTransaction == active.TransactionId)
            return ("session-not-owner", false);
        if (await cat.ReadPttAsync(token))
        {
            await cat.SetPttAsync(false, token);
            if (await cat.ReadPttAsync(token))
                throw new IOException("PTT remained ON after disconnect.");
        }
        journal.Clear();
        _owner = null;
        ++_epoch;
        return ("session-released", true);
    }

    private async Task<(string Description, bool Changed)> StopAsync(CancellationToken token)
    {
        _digitalPaused = true;
        bool stoppedCw = _cwActive is not null;
        if (_cwActive is { } cw) await StopCwLockedAsync(cw);
        if (stoppedCw && _owner is null) return ("cw-stopped", true);
        if (_owner is null) return ("no-owned-transmission", false);
        var audioError = StopLocalWaveformLocked();
        if (await cat.ReadPttAsync(token))
        {
            await cat.SetPttAsync(false, token);
            if (await cat.ReadPttAsync(token))
                throw new IOException("PTT remained ON after STOP.");
        }
        journal.Clear();
        _owner = null;
        ++_epoch;
        if (audioError is not null) throw new IOException("Local audio stop failed; PTT released.", audioError);
        return ("owned-ptt-released", true);
    }
}
