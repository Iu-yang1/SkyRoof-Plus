namespace SkyRoof.CW
{
  public readonly record struct CwTransmitState(
    bool Armed,
    bool Sending,
    string ActiveText,
    CwKeyerStatus? RadioStatus,
    DateTime? WatchdogDueUtc,
    string? LastError);

  /// <summary>
  /// Manual CW keying via SkyCAT Command 17. No persistent enable flag or
  /// separate Arm action is required: sending prepares context on demand.
  /// Every send retains one SkyCAT TCP lease until STOP or watchdog expiry.
  /// </summary>
  public sealed class CwTransmitController :
    IAsyncDisposable
  {
    private CwConsoleSettings settings;
    private readonly ICwKeyerSessionFactory sessionFactory;
    private readonly ICwTransmitInterlock transmitInterlock;
    private readonly SemaphoreSlim operationLock =
      new(1, 1);

    private ICwKeyerSession? activeSession;
    private Guid? activeCalibrationId, lastCalibrationId;
    private long? activeCalibrationTxHz;
    private string? lastCalibrationError;
    public const string CalibrationText = "TTTTTTTTTTTT";
    internal static readonly TimeSpan CalibrationLimit = TimeSpan.FromMinutes(2);
    private CancellationTokenSource? watchdogStop;
    private Task? watchdogTask;
    private Task? interlockMonitorTask;

    private CwTransmitInterlockSnapshot? armedInterlock;
    private CwTransmitInterlockSnapshot? activeInterlock;

    private bool armed;
    private string activeText =
      string.Empty;
    private CwKeyerStatus? radioStatus;
    private DateTime? watchdogDueUtc;
    private string? lastError;
    private bool disposed;

    public event EventHandler? StateChanged;

    public CwTransmitController(
      CwConsoleSettings settings)
      : this(
          settings,
          new CwKeyerTcpSessionFactory(),
          NullCwTransmitInterlock.Instance)
    {
    }

    public CwTransmitController(
      CwConsoleSettings settings,
      ICwTransmitInterlock transmitInterlock)
      : this(
          settings,
          new CwKeyerTcpSessionFactory(),
          transmitInterlock)
    {
    }

    public CwTransmitController(
      CwConsoleSettings settings,
      ICwKeyerSessionFactory sessionFactory,
      ICwTransmitInterlock? transmitInterlock = null)
    {
      this.settings =
        settings ??
        throw new ArgumentNullException(
          nameof(settings));

      this.sessionFactory =
        sessionFactory ??
        throw new ArgumentNullException(
          nameof(sessionFactory));

      this.transmitInterlock =
        transmitInterlock ??
        NullCwTransmitInterlock.Instance;
    }

    public bool TxCatWritesFrozen =>
      transmitInterlock.TxWritesFrozen;

    public CwTransmitInterlockSnapshot? CurrentInterlock
    {
      get
      {
        lock (this)
          return activeInterlock ??
            armedInterlock;
      }
    }

    public CwTransmitState State
    {
      get
      {
        lock (this)
        {
          return new(
            armed,
            activeSession != null,
            activeText,
            radioStatus,
            watchdogDueUtc,
            lastError);
        }
      }
    }

    public async Task ApplySettingsAsync(
      CwConsoleSettings newSettings)
    {
      ThrowIfDisposed();
      ArgumentNullException.ThrowIfNull(
        newSettings);

      bool safetyBoundaryChanged;
      bool mustStop;

      lock (this)
      {
        CwConsoleSettings previous =
          settings;

        safetyBoundaryChanged =
          newSettings.CwKeyerPort !=
            previous.CwKeyerPort;

        settings = newSettings;
        mustStop =
          safetyBoundaryChanged &&
          (armed ||
           activeSession != null);

        if (safetyBoundaryChanged)
        {
          armed = false;
          armedInterlock = null;
        }
      }

      OnStateChanged();

      if (!mustStop)
        return;

      // The new safety setting is already authoritative before touching the
      // network. Even if STOP fails, subsequent Send/Arm calls see the new
      // disabled/changed configuration. An active session does not need the
      // configured port to stop because it retains its original TCP lease.
      await StopAsync();
    }

    public void Arm()
    {
      ThrowIfDisposed();

      CwTransmitInterlockSnapshot snapshot =
        transmitInterlock.CaptureForArm();

      lock (this)
      {
        armed = true;
        armedInterlock = snapshot;
        lastError = null;
      }

      OnStateChanged();
    }

    public async Task DisarmAsync()
    {
      ThrowIfDisposed();

      Exception? stopError = null;

      try
      {
        await StopAsync();
      }
      catch (Exception ex)
      {
        stopError = ex;
      }

      lock (this)
      {
        armed = false;
        armedInterlock = null;
      }

      OnStateChanged();

      if (stopError != null)
        throw stopError;
    }

    public async Task<CwKeyerStatus>
      QueryStatusAsync(
        CancellationToken cancellationToken = default)
    {
      ThrowIfDisposed();

      await operationLock.WaitAsync(
        cancellationToken);

      try
      {
        await using ICwKeyerSession session =
          await sessionFactory.ConnectAsync(
            settings.CwKeyerPort,
            cancellationToken);

        CwKeyerStatus status =
          await session.GetStatusAsync(
            cancellationToken);

        CwTransmitInterlockSnapshot? armedSnapshot;
        lock (this)
          armedSnapshot = armed
            ? armedInterlock
            : null;

        if (armedSnapshot.HasValue)
        {
          CwTransmitInterlockSnapshot current =
            transmitInterlock.PrepareForSend(
              armedSnapshot.Value);
          transmitInterlock.ValidateHardware(
            current,
            status);
        }

        lock (this)
        {
          radioStatus = status;
          lastError = null;
        }

        OnStateChanged();
        return status;
      }
      catch (Exception ex)
      {
        SetError(ex);
        throw;
      }
      finally
      {
        operationLock.Release();
      }
    }

    public async Task<CwKeyerStatus> SetKeySpeedAsync(
      double wpm,
      CancellationToken cancellationToken = default)
    {
      ThrowIfDisposed();
      int expectedRaw =
        CwMessageTiming.WpmToRawKeySpeed(wpm);

      await operationLock.WaitAsync(
        cancellationToken);

      try
      {
        lock (this)
        {
          if (activeSession != null)
            throw new InvalidOperationException(
              "CW key speed cannot be changed while a message is active.");
        }

        await using ICwKeyerSession session =
          await sessionFactory.ConnectAsync(
            settings.CwKeyerPort,
            cancellationToken);

        CwKeySpeedResult result =
          await session.SetWpmAsync(
            wpm,
            cancellationToken);

        if (result.KeySpeedRaw != expectedRaw)
          throw new InvalidOperationException(
            $"SkyCAT verified an unexpected key-speed value: requested raw {expectedRaw}, got {result.KeySpeedRaw}.");

        CwKeyerStatus status =
          await session.GetStatusAsync(
            cancellationToken);

        if (status.KeySpeedRaw != result.KeySpeedRaw)
          throw new InvalidOperationException(
            $"CW key-speed verification changed between SETWPM and STATUS: {result.KeySpeedRaw} -> {status.KeySpeedRaw}.");

        lock (this)
        {
          radioStatus = status;
          lastError = null;
        }

        OnStateChanged();
        return status;
      }
      catch (Exception ex)
      {
        SetError(ex);
        throw;
      }
      finally
      {
        operationLock.Release();
      }
    }

    public Task SendAsync(string text, CancellationToken cancellationToken = default) =>
      SendCoreAsync(text, null, null, cancellationToken);

    // A finite Command-17 message, not an unbounded carrier or PTT request.
    public Task SendCalibrationAsync(Guid id, long expectedTxHz,
      CancellationToken cancellationToken = default) =>
      SendCoreAsync(CalibrationText, id, expectedTxHz, cancellationToken);

    public bool IsCalibrationSending(Guid id)
    {
      lock (this)
        return activeCalibrationId == id;
    }

    public long? GetCalibrationTxHz(Guid id)
    {
      lock (this)
        return activeCalibrationId == id ? activeCalibrationTxHz : null;
    }

    public string? GetCalibrationError(Guid id)
    {
      lock (this)
        return lastCalibrationId == id ? lastCalibrationError : null;
    }

    // A delayed AFC cancellation must never stop a subsequent CW Console QSO.
    public async Task StopCalibrationAsync(Guid id)
    {
      lock (this)
        if (activeCalibrationId == id) watchdogStop?.Cancel();
      await operationLock.WaitAsync();
      try
      {
        if (IsCalibrationSending(id))
          await StopCoreAsync(CancellationToken.None, reportError: true);
      }
      finally
      {
        operationLock.Release();
      }
    }

    private async Task SendCoreAsync(string text, Guid? calibrationId,
      long? expectedTxHz, CancellationToken cancellationToken)
    {
      ThrowIfDisposed();
      CwMessageTiming.ValidateText(text);

      await operationLock.WaitAsync(cancellationToken);

      ICwKeyerSession? session = null;

      try
      {
        CwTransmitInterlockSnapshot sendSnapshot=PrepareSendSnapshot();
        transmitInterlock.SetTxWritesFrozen(true);

        session=await sessionFactory.ConnectAsync(settings.CwKeyerPort,cancellationToken);

        CwKeyerStatus status=await session.GetStatusAsync(cancellationToken);

        EnsureReady(status);
        transmitInterlock.ValidateHardware(sendSnapshot,status);

        await SendKeyerMessageAsync(session,status,sendSnapshot,text,expectedTxHz,cancellationToken);

        TimeSpan watchdog = calibrationId.HasValue ? CalibrationLimit :
          CwMessageTiming.ComputeWatchdog(text, status.KeySpeedRaw);

        DateTime due=DateTime.UtcNow+watchdog;

        CancellationTokenSource watchdogCts=new();

        lock (this)
        {
          activeSession = session;
          activeCalibrationId = calibrationId;
          activeCalibrationTxHz = calibrationId.HasValue ? status.ActualTxFrequencyHz : null;
          if (calibrationId.HasValue)
          {
            lastCalibrationId = calibrationId;
            lastCalibrationError = null;
          }
          session = null;
          activeInterlock = sendSnapshot;
          activeText = text;
          radioStatus = status;
          watchdogDueUtc = due;
          watchdogStop = watchdogCts;
          lastError = null;
        }

        watchdogTask = calibrationId is Guid repeatId
          ? RunCalibrationRepeatAsync(repeatId, status, due, watchdogCts.Token)
          : RunWatchdogAsync(watchdog, watchdogCts.Token);

        interlockMonitorTask=RunInterlockMonitorAsync(sendSnapshot,watchdogCts.Token);

        OnStateChanged();
      }
      catch (Exception ex)
      {
        if (session != null)
          await session.DisposeAsync();

        if (activeSession == null)
          transmitInterlock.SetTxWritesFrozen(false);

        SetError(ex);
        throw;
      }
      finally
      {
        operationLock.Release();
      }
    }

    private CwTransmitInterlockSnapshot PrepareSendSnapshot()
    {
      CwTransmitInterlockSnapshot armSnapshot;

      lock (this)
      {
        if (activeSession != null)
          throw new InvalidOperationException(
            "A CW message is already active.");

        // A fresh explicit Send must not require a separate Arm phase.
        // In particular a prior STOP or settings restart must not
        // permanently disable subsequent manually requested keying.
        if (!armed || !armedInterlock.HasValue)
        {
          armedInterlock = transmitInterlock.CaptureForArm();
          armed = true;
        }

        armSnapshot = armedInterlock.Value;
      }

      return transmitInterlock.PrepareForSend(armSnapshot);
    }

    private static async Task SendKeyerMessageAsync(ICwKeyerSession session,CwKeyerStatus status,
      CwTransmitInterlockSnapshot sendSnapshot,string text,long? expectedTxHz,CancellationToken cancellationToken)
    {
      // Satellite sends use SkyCAT's SENDHZ command so the actual TX VFO is
      // re-read and compared inside the same serial/lease critical section
      // immediately before Command 17. Terrestrial operation preserves the
      // legacy SEND command.
      if (expectedTxHz is long calibrationHz)
      {
        if (status.ActualTxFrequencyHz is not long actualHz ||
            Math.Abs(actualHz - calibrationHz) > 100)
          throw new InvalidOperationException("CW calibration TX frequency does not match the active uplink.");
        // The read-back RF must be exactly the RF used for this burst.
        // SENDHZ compares it again inside the hardware transaction.
        await session.SendGuardedAsync(actualHz, 0, text, cancellationToken);
      }
      else if (sendSnapshot.RequiresHardwareFrequencyGuard)
      {
        await session.SendGuardedAsync(
          sendSnapshot.ExpectedCatTxHz,
          sendSnapshot.FrequencyToleranceHz,
          text,
          cancellationToken);
      }
      else
      {
        await session.SendAsync(
          text,
          cancellationToken);
      }

    }

    public async Task StopAsync(
      CancellationToken cancellationToken = default)
    {
      ThrowIfDisposed();

      await operationLock.WaitAsync(
        cancellationToken);

      try
      {
        await StopCoreAsync(
          cancellationToken,
          reportError: true);
      }
      finally
      {
        operationLock.Release();
      }
    }

    private async Task StopCoreAsync(
      CancellationToken cancellationToken,
      bool reportError)
    {
      ICwKeyerSession? session;

      lock (this)
      {
        session = activeSession;
        activeSession = null;
        activeInterlock = null;

        watchdogStop?.Cancel();
        watchdogStop?.Dispose();
        watchdogStop = null;
        watchdogDueUtc = null;
        activeText = string.Empty;
      }

      if (session == null)
      {
        transmitInterlock.SetTxWritesFrozen(
          false);
        OnStateChanged();
        return;
      }

      Exception? error = null;

      try
      {
        await session.StopAsync(
          cancellationToken);
      }
      catch (Exception ex)
      {
        // Closing the connection is itself a second fail-safe: SkyCAT's
        // per-client disconnect handler issues Command 17 FF and keeps an
        // uncertain lease fail-closed if that STOP cannot be confirmed.
        error = ex;
      }
      finally
      {
        try
        {
          await session.DisposeAsync();
        }
        catch (Exception ex)
        {
          error ??= ex;
        }
        finally
        {
          lock (this)
          {
            if (activeCalibrationId.HasValue)
              lastCalibrationError = error?.Message;
            activeCalibrationId = null;
            activeCalibrationTxHz = null;
          }
          transmitInterlock.SetTxWritesFrozen(false);
        }
      }

      if (error == null)
      {
        lock (this)
          lastError = null;

        OnStateChanged();
        return;
      }

      SetError(error);

      if (reportError)
        throw error;
    }

    // Command 17 only sends finite text. Reuse the connection and serialize
    // STOP/idle readback/re-send under the same controller operation lock.
    // Never enqueue a new burst after an operator STOP or a failed readback.
    private async Task RunCalibrationRepeatAsync(Guid id, CwKeyerStatus status,
      DateTime due, CancellationToken token)
    {
      try
      {
        while (true)
        {
          TimeSpan remaining = due - DateTime.UtcNow;
          if (remaining <= TimeSpan.Zero) break;
          TimeSpan delay = CwMessageTiming.EstimateDuration(CalibrationText, status.Wpm)
            + TimeSpan.FromMilliseconds(250);
          await Task.Delay(delay < remaining ? delay : remaining, token);
          if (DateTime.UtcNow >= due) break;

          await operationLock.WaitAsync(token);
          try
          {
            token.ThrowIfCancellationRequested();
            if (!IsCalibrationSending(id) || activeSession is not { } session ||
                GetCalibrationTxHz(id) is not long hz) return;
            await session.StopAsync(token);
            // Semi break-in may hold TX after the final dash. Require hardware
            // RX before the next SENDHZ; a concurrent PTT owner is rejected.
            DateTime rxDeadline = DateTime.UtcNow.AddSeconds(5);
            do
            {
              token.ThrowIfCancellationRequested();
              status = await session.GetStatusAsync(token);
              if (status.ReadyToSend) break;
              if (status.Lease != "IDLE" || status.Mode is not ("CW" or "CW-R") ||
                  status.BreakIn == 0 || DateTime.UtcNow >= rxDeadline)
                throw new InvalidOperationException("CW calibration cannot restart: radio did not return to idle CW.");
              await Task.Delay(100, token);
            } while (true);
            if (DateTime.UtcNow >= due) break;
            if (status.ActualTxFrequencyHz != hz)
              throw new InvalidOperationException("CW calibration TX frequency changed between bursts.");
            token.ThrowIfCancellationRequested();
            await session.SendGuardedAsync(hz, 0, CalibrationText, token);
          }
          finally { operationLock.Release(); }
        }
        await StopCalibrationAsync(id);
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested)
      {
        Serilog.Log.Debug("CW calibration repeat cancelled");
      }
      catch (Exception ex)
      {
        string error = ex.Message;
        try { await StopCalibrationAsync(id); }
        catch (Exception stopError) { error += "; STOP: " + stopError.Message; }
        lock (this)
          if (lastCalibrationId == id) lastCalibrationError = error;
        SetError(new InvalidOperationException(error, ex));
      }
    }

    private async Task RunWatchdogAsync(
      TimeSpan delay,
      CancellationToken cancellationToken)
    {
      try
      {
        await Task.Delay(
          delay,
          cancellationToken);

        await StopAsync(
          CancellationToken.None);
      }
      catch (OperationCanceledException)
      {
        Serilog.Log.Debug("CW watchdog cancelled during shutdown");
      }
      catch (ObjectDisposedException)
      {
        Serilog.Log.Warning("CW watchdog session disposed before STOP status could be confirmed");
      }
      catch (Exception ex)
      {
        SetError(
          new InvalidOperationException(
            "CW watchdog STOP failed. SkyCAT connection teardown was used as the secondary fail-safe.",
            ex));
      }
    }

    private async Task RunInterlockMonitorAsync(
      CwTransmitInterlockSnapshot active,
      CancellationToken cancellationToken)
    {
      try
      {
        while (true)
        {
          await Task.Delay(
            TimeSpan.FromMilliseconds(100),
            cancellationToken);

          transmitInterlock.ValidateDuringSend(
            active);
        }
      }
      catch (OperationCanceledException)
      {
        Serilog.Log.Debug("CW interlock monitor cancelled during shutdown");
      }
      catch (ObjectDisposedException)
      {
        Serilog.Log.Warning("CW interlock monitor endpoint disposed unexpectedly");
      }
      catch (Exception safetyError)
      {
        lock (this)
        {
          armed = false;
          armedInterlock = null;
        }

        Exception? stopError = null;
        try
        {
          await StopAsync(
            CancellationToken.None);
        }
        catch (Exception ex)
        {
          stopError = ex;
        }

        InvalidOperationException error =
          stopError == null
            ? new InvalidOperationException(
                "CW satellite TX interlock changed during transmission. The message was stopped and TX was disarmed.",
                safetyError)
            : new InvalidOperationException(
                "CW satellite TX interlock changed and the explicit STOP also failed. SkyCAT connection teardown remains the secondary fail-safe.",
                new AggregateException(
                  safetyError,
                  stopError));

        SetError(error);
        OnStateChanged();
      }
    }

    private static void EnsureReady(
      CwKeyerStatus status)
    {
      if (status.Lease != "IDLE")
        throw new InvalidOperationException(
          $"SkyCAT CW keyer is {status.Lease}.");

      if (status.Mode is not ("CW" or "CW-R"))
        throw new InvalidOperationException(
          "TX VFO must already be in CW or CW-R.");

      if (status.BreakIn == 0)
        throw new InvalidOperationException(
          "Icom BK-IN must already be Semi or Full.");

      if (status.Transmitting)
        throw new InvalidOperationException(
          "The radio is already transmitting.");
    }

    private void SetError(
      Exception ex)
    {
      lock (this)
        lastError =
          ex.Message;

      OnStateChanged();
    }

    private void OnStateChanged() =>
      StateChanged?.Invoke(
        this,
        EventArgs.Empty);

    private void ThrowIfDisposed()
    {
      ObjectDisposedException.ThrowIf(
        disposed,
        this);
    }

    public async ValueTask DisposeAsync()
    {
      if (disposed)
        return;

      Exception? stopError = null;

      try
      {
        await StopAsync();
      }
      catch (Exception ex)
      {
        stopError = ex;
      }

      lock (this)
      {
        armed = false;
        armedInterlock = null;
        activeInterlock = null;
        disposed = true;
      }

      watchdogStop?.Cancel();
      watchdogStop?.Dispose();
      transmitInterlock.SetTxWritesFrozen(
        false);
      operationLock.Dispose();

      OnStateChanged();
      GC.SuppressFinalize(this);

      // Shutdown must continue even if the explicit STOP failed: disposing the
      // TCP session already triggered the SkyCAT disconnect fail-safe. Preserve
      // the error in state rather than throwing from application teardown.
      if (stopError != null)
        SetError(stopError);
    }
  }
}
