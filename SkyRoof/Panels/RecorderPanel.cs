using MathNet.Numerics;
using MultimediaTimer;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Serilog;
using VE3NEA;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof
{
  public partial class RecorderPanel : DockContent
  {
    private readonly Context ctx = null!;
    private const int PLAYBACK_TIMER_INTERVAL_MS = 20;
    private const int PLAYBACK_UI_INTERVAL_MS = 100;
    private System.Windows.Forms.Timer? recordingTimer;
    private System.Windows.Forms.Timer? playbackUiTimer;
    private MultimediaTimer.Timer? playbackTimer;
    private RecordingManager recordingManager = null!;
    private DateTime RecordingStart;
    private readonly ToolStripMenuItem audioSourceMenu = new("Audio Source");
    private readonly ToolStripMenuItem iqSourceMenu = new("I/Q Source");

    private string? lastStatusKey;
    private object?[] lastStatusArgs = Array.Empty<object?>();

    private void SetLocalizedStatus(string key, params object?[] args)
    {
      lastStatusKey = key;
      lastStatusArgs = args;
      StatusLabel.Text = UiLocalizationService.Format(key, args);
    }

    internal void RefreshLocalizedUi()
    {
      UiLocalizationService.ApplyStaticControls(this);
      // The DPI acceptance harness re-parents the actual Recorder controls
      // onto a capture canvas. Refresh these buttons directly so localization
      // still reaches them when they are no longer children of this DockContent.
      RecordBtn.Text = UiLocalizationService.Get("Control.RecorderPanel.RecordBtn");
      LoadBtn.Text = UiLocalizationService.Get("Control.RecorderPanel.LoadBtn");
      SaveBtn.Text = UiLocalizationService.Get("Control.RecorderPanel.SaveBtn");
      PlaybackBtn.Text = UiLocalizationService.Get("Control.RecorderPanel.PlaybackBtn");
      audioSourceMenu.Text = UiLocalizationService.Get("Recorder.AudioSource");
      iqSourceMenu.Text = UiLocalizationService.Get("Recorder.IqSource");
      foreach (ToolStripMenuItem item in audioSourceMenu.DropDownItems.OfType<ToolStripMenuItem>())
        if (item.Tag is RecordingAudioSource source)
          item.Text = UiLocalizationService.Get(source switch
          {
            RecordingAudioSource.Auto => "Recorder.SourceAuto",
            RecordingAudioSource.Sdr => "Recorder.SourceSdr",
            RecordingAudioSource.WasapiCapture => "Recorder.SourceCapture",
            RecordingAudioSource.RsBa1Loopback => "Recorder.SourceLoopback",
            RecordingAudioSource.IfAfDemodulated => "Recorder.SourceIfAf",
            RecordingAudioSource.IfRaw => "Recorder.SourceRawIf",
            RecordingAudioSource.NativeIcomAf => "Recorder.SourceNativeIcom",
            _ => "Recorder.SourceAuto"
          });
      foreach (ToolStripMenuItem item in iqSourceMenu.DropDownItems.OfType<ToolStripMenuItem>())
        if (item.Tag is RecordingIqSource source)
          item.Text = UiLocalizationService.Get(source == RecordingIqSource.Sdr
            ? "Recorder.IqSdr" : "Recorder.IqIf");
      RecordAudioMNU.Text = UiLocalizationService.Get("Recorder.RecordAudio");
      RecordIqMNU.Text = UiLocalizationService.Get("Recorder.RecordIq");
      SaveMp3MNU.Text = UiLocalizationService.Get("Recorder.SaveMp3");
      SaveWavMNU.Text = UiLocalizationService.Get("Recorder.SaveWav");
      toolTip1.SetToolTip(RecordBtn, UiLocalizationService.Get(
        recordingManager.IsRecording ? "Recorder.StopRecording" : "Recorder.RecordAudio"));
      toolTip1.SetToolTip(PlaybackBtn, UiLocalizationService.Get(
        recordingManager.IsPlayingBack ? "Recorder.StopPlayback" : "Recorder.StartPlayback"));
      if (recordingManager.IsRecording) RefreshRecordingStatus();
      else if (recordingManager.IsPlayingBack) UpdatePlaybackStatus();
      else StatusLabel.Text = lastStatusKey == null
        ? UiLocalizationService.Get("Recorder.Ready")
        : UiLocalizationService.Format(lastStatusKey, lastStatusArgs);
    }

    private void RefreshRecordingStatus()
    {
      if (recordingManager.SamplesInBuffer == 0 &&
          (DateTime.UtcNow - recordingManager.RecordingStartTime).TotalSeconds > 3)
      {
        SetLocalizedStatus("Recorder.NoSamples", recordingManager.RecordingSourceStatus);
        return;
      }
      if (recordingManager.IsAudioSilent)
      {
        SetLocalizedStatus("Recorder.SilentInput", recordingManager.RecordingSourceStatus);
        return;
      }
      TimeSpan elapsed = DateTime.UtcNow - recordingManager.RecordingStartTime;
      SetLocalizedStatus("Recorder.Recording",
        recordingManager.IsRecordingAudio
          ? UiLocalizationService.Get("Recorder.Audio") : "I/Q",
        elapsed.ToString(@"mm\:ss"));
    }

    public RecordingEvents RecordingEvents => recordingManager.RecordingEvents;
    internal bool isPlayingBack => recordingManager?.IsPlayingBack == true;

    //----------------------------------------------------------------------------------------------
    //                                        startup
    //----------------------------------------------------------------------------------------------
    public RecorderPanel()
    {
      InitializeComponent();
    }

    public RecorderPanel(Context ctx)
    {
      InitializeComponent();

      this.ctx = ctx;
      recordingManager = new(ctx);
      WaveformWidget.RecordingManager = recordingManager;
      WaveformWidget.GainDb = GainSlider.Value;
      Log.Information("Creating RecorderPanel");

      ctx.RecorderPanel = this;
      ctx.Presentation.SetPanelOpen(DesktopPanel.Recorder, true);

      // Initialize recording timer
      recordingTimer = new System.Windows.Forms.Timer();
      recordingTimer.Interval = 1000;
      recordingTimer.Tick += RecordingTimer_Tick;

      playbackUiTimer = new System.Windows.Forms.Timer();
      playbackUiTimer.Interval = PLAYBACK_UI_INTERVAL_MS;
      playbackUiTimer.Tick += PlaybackUiTimer_Tick;

      playbackTimer = new MultimediaTimer.Timer();
      playbackTimer.Mode = TimerMode.Periodic;
      playbackTimer.Interval = TimeSpan.FromMilliseconds(PLAYBACK_TIMER_INTERVAL_MS);
      playbackTimer.Resolution = TimeSpan.FromMilliseconds(1);
      playbackTimer.Elapsed += PlaybackTimer_Elapsed;

      InitAudioSourceMenu();
      ApplySettings();
    }

    private void InitAudioSourceMenu()
    {
      // The CW Console input is independent of Recorder. Users must be able
      // to choose the *actual* audio endpoint being recorded.
      foreach (RecordingAudioSource source in Enum.GetValues<RecordingAudioSource>())
      {
        var item = new ToolStripMenuItem(source switch
        {
          RecordingAudioSource.Auto => "Auto (SDR, IF->AF, native Icom AF, RS-BA1)",
          RecordingAudioSource.Sdr => "SkyRoof SDR",
          RecordingAudioSource.WasapiCapture => "Windows AF capture (USB / CABLE Output)",
          RecordingAudioSource.RsBa1Loopback => "RS-BA1 playback (WASAPI loopback)",
          RecordingAudioSource.IfAfDemodulated => "IF -> AF decoded PCM (direct, 48 kHz)",
          RecordingAudioSource.IfRaw => "Raw 12-kHz IF (48-kHz .if.wav)",
          RecordingAudioSource.NativeIcomAf => "Icom LAN/WLAN native AF (48 kHz)",
          _ => source.ToString()
        }) { Tag = source };

        item.Click += (_, _) =>
        {
          ctx.Settings.Audio.RecorderSource = source;
          ctx.Settings.SaveToFile();
          UpdateAudioSourceMenu();
        };
        audioSourceMenu.DropDownItems.Add(item);
      }

      RecordMenu.Items.Add(new ToolStripSeparator());
      RecordMenu.Items.Add(audioSourceMenu);
      foreach (RecordingIqSource source in Enum.GetValues<RecordingIqSource>())
      {
        var item = new ToolStripMenuItem(source switch
        {
          RecordingIqSource.Sdr => "SkyRoof SDR I/Q",
          RecordingIqSource.If12k => "12-kHz IF -> complex I/Q (48-kHz .iq.wav)",
          _ => source.ToString()
        }) { Tag = source };
        item.Click += (_, _) =>
        {
          ctx.Settings.Audio.RecorderIqSource = source;
          ctx.Settings.SaveToFile();
          UpdateAudioSourceMenu();
        };
        iqSourceMenu.DropDownItems.Add(item);
      }
      RecordMenu.Items.Add(iqSourceMenu);
      UpdateAudioSourceMenu();
    }

    private void UpdateAudioSourceMenu()
    {
      foreach (ToolStripMenuItem item in audioSourceMenu.DropDownItems.OfType<ToolStripMenuItem>())
        item.Checked = item.Tag is RecordingAudioSource source &&
                       source == ctx.Settings.Audio.RecorderSource;
      foreach (ToolStripMenuItem item in iqSourceMenu.DropDownItems.OfType<ToolStripMenuItem>())
        item.Checked = item.Tag is RecordingIqSource source &&
                       source == ctx.Settings.Audio.RecorderIqSource;
    }

    private void RecorderPanel_Shown(object sender, EventArgs e)
    {
      // Restore splitter positions or other UI state from settings if needed
      // SplitContainer.SplitterDistance = ctx.Settings.Recorder.SplitterDistance;
    }

    private void RecorderPanel_FormClosing(object sender, FormClosingEventArgs e)
    {
      Log.Information("Closing RecorderPanel");

      // Stop recording if active
      if (recordingManager.IsRecording) StopRecording();
      if (recordingManager.IsPlayingBack) StopPlayback();

      // Dispose timer
      recordingTimer?.Stop();
      recordingTimer?.Dispose();
      playbackUiTimer?.Stop();
      playbackUiTimer?.Dispose();
      if (playbackTimer != null)
      {
        playbackTimer.Stop();
        playbackTimer.Elapsed -= PlaybackTimer_Elapsed;
        playbackTimer = null;
      }

      recordingManager.Dispose();
      ctx.RecorderPanel = null;
      ctx.Presentation.SetPanelOpen(DesktopPanel.Recorder, false);

      // Save UI state to settings if needed
      // ctx.Settings.Recorder.SplitterDistance = SplitContainer.SplitterDistance;

      // Dispose of any resources here
    }

    public void ApplySettings()
    {
      // Apply settings when the panel is created or settings are changed
      // var sett = ctx.Settings.Recorder;
    }




    //----------------------------------------------------------------------------------------------
    //                                        commands
    //----------------------------------------------------------------------------------------------
    private void RecordBtn_Click(object sender, EventArgs e)
    {
      if (recordingManager.IsRecording) StopRecording();
      else if (ModifierKeys.HasFlag(Keys.Control)) RecordIqMNU_Click(sender, e);
      else RecordAudioMNU_Click(sender, e);
    }

    private void RecordMenuBtn_Click(object sender, EventArgs e)
    {
      UpdateAudioSourceMenu();
      RecordMenu.Show(RecordMenuBtn, new Point(0, RecordMenuBtn.Height));
    }

    private void RecordAudioMNU_Click(object sender, EventArgs e)
    {
      StartRecording(true);
    }

    private void RecordIqMNU_Click(object sender, EventArgs e)
    {
      StartRecording(false);
    }

    private void SaveBtn_Click(object sender, EventArgs e)
    {
      if (recordingManager.IsRecordingAudio &&
          recordingManager.ActiveAudioSource != RecordingAudioSource.IfRaw)
        SaveMp3MNU_Click(sender, e);
      else SaveWavMNU_Click(sender, e);
    }

    private void SaveMenuBtn_Click(object sender, EventArgs e)
    {
      SaveMp3MNU.Enabled = recordingManager.IsRecordingAudio &&
        recordingManager.ActiveAudioSource != RecordingAudioSource.IfRaw;
      SaveMenu.Show(SaveMenuBtn, new Point(0, SaveMenuBtn.Height));
    }

    private void SaveMp3MNU_Click(object sender, EventArgs e)
    {
      SaveRecordingWithDialog("mp3");
    }

    private void SaveWavMNU_Click(object sender, EventArgs e)
    {
      SaveRecordingWithDialog("wav");
    }

    private void LoadBtn_Click(object sender, EventArgs e)
    {
      using var dialog = new OpenFileDialog();
      dialog.Filter = UiLocalizationService.Get("Recorder.LoadFilter");
      dialog.InitialDirectory = GetRecordingsPath();
      dialog.Title = UiLocalizationService.Get("Recorder.LoadTitle");

      if (dialog.ShowDialog() != DialogResult.OK) return;

      try
      {
        LoadRecording(dialog.FileName);
      }
      catch (Exception ex)
      {
        MessageBox.Show(UiLocalizationService.Format("Recorder.LoadError", ex.Message),
          UiLocalizationService.Get("Common.Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        Log.Error(ex, "Error loading recording");
      }
    }

    private void PlaybackBtn_Click(object sender, EventArgs e)
    {
      if (PlaybackBtn.BackColor == Color.LightGreen) StopPlayback();
      else StartPlayback();
    }




    //----------------------------------------------------------------------------------------------
    //                                        record
    //----------------------------------------------------------------------------------------------
    private void StartRecording(bool isAudio)
    {
      try { recordingManager.StartRecording(isAudio); }
      catch (Exception ex)
      {
        RecordBtn.BackColor = Color.Transparent;
        SetLocalizedStatus("Recorder.Failed", ex.Message);
        Log.Warning(ex, "Recorder could not start {Kind} source", isAudio ? "AF" : "IQ");
        MessageBox.Show(this, ex.Message, UiLocalizationService.Get("Panel.Recorder"), MessageBoxButtons.OK,
          MessageBoxIcon.Warning);
        return;
      }
      RecordBtn.BackColor = Color.LightCoral;
      RefreshRecordingStatus();
      recordingTimer?.Start();
      RecordingStart = DateTime.Now;
      if (isAudio)
        Log.Information("Recorder input selected: {Source}", recordingManager.RecordingSourceStatus);

      // Disable controls during recording
      RecordMenuBtn.Enabled = false;
      SetSaveButtonsEnabled(false);
      LoadBtn.Enabled = false;
      PlaybackBtn.Enabled = false;
      toolTip1.SetToolTip(RecordBtn, UiLocalizationService.Get("Recorder.StopRecording"));

      WaveformWidget.Invalidate();
    }

    private void StopRecording()
    {
      TimeSpan duration = recordingManager.StopRecording();

      RecordBtn.BackColor = Color.Transparent;
      recordingTimer?.Stop();

      if (!recordingManager.HasData)
        SetLocalizedStatus("Recorder.Empty", recordingManager.RecordingSourceStatus);
      else if (recordingManager.IsRecordingAudio && recordingManager.NonSilentAudioSamples == 0)
        SetLocalizedStatus("Recorder.EmptyAudio", recordingManager.RecordingSourceStatus);
      else
        SetLocalizedStatus("Recorder.Stopped", duration.ToString(@"mm\:ss"),
          recordingManager.SamplesInBuffer);
      Log.Information($"Recording stopped - {recordingManager.SamplesInBuffer} samples recorded");

      // Enable Save button if we have data
      SetSaveButtonsEnabled(recordingManager.HasData);

      // Re-enable controls
      RecordMenuBtn.Enabled = true;
      LoadBtn.Enabled = true;
      PlaybackBtn.Enabled = recordingManager.HasData;
      toolTip1.SetToolTip(RecordBtn, UiLocalizationService.Get("Recorder.RecordAudio"));

      WaveformWidget.Invalidate();
    }

    private void SetSaveButtonsEnabled(bool enabled)
    {
      SaveBtn.Enabled = enabled;
      SaveMenuBtn.Enabled = enabled;
    }

    private void HandleBufferFull()
    {
      StopRecording();
      SetLocalizedStatus("Recorder.BufferFull");
    }




    //----------------------------------------------------------------------------------------------
    //                                        play back
    //----------------------------------------------------------------------------------------------
    private void StartPlayback()
    {
      bool iq = !recordingManager.IsRecordingAudio;
      if (iq) ctx.TelemetryPanel?.SetIqReplayActive(true);
      if (!recordingManager.StartPlayback())
      {
        if (iq) ctx.TelemetryPanel?.SetIqReplayActive(false);
        return;
      }

      PlaybackBtn.BackColor = Color.LightGreen;
      toolTip1.SetToolTip(PlaybackBtn, UiLocalizationService.Get("Recorder.StopPlayback"));
      UpdatePlaybackStatus();
      Log.Information("Starting playback");

      RecordBtn.Enabled = false;
      RecordMenuBtn.Enabled = false;
      LoadBtn.Enabled = false;
      SetSaveButtonsEnabled(false);

      playbackUiTimer?.Start();
      playbackTimer?.Start();
      WaveformWidget.Invalidate();
    }

    private void StopPlayback(bool resetPosition = false)
    {
      playbackUiTimer?.Stop();
      playbackTimer?.Stop();
      recordingManager.StopPlayback(resetPosition);
      ctx.TelemetryPanel?.SetIqReplayActive(false);

      PlaybackBtn.BackColor = Color.Transparent;
      toolTip1.SetToolTip(PlaybackBtn, UiLocalizationService.Get("Recorder.StartPlayback"));
      SetLocalizedStatus("Recorder.PlaybackStopped");
      Log.Information("Playback stopped");

      RecordBtn.Enabled = true;
      RecordMenuBtn.Enabled = true;
      LoadBtn.Enabled = true;
      SetSaveButtonsEnabled(recordingManager.HasData);
      WaveformWidget.Invalidate();
    }

    private void PlaybackTimer_Elapsed(object? sender, EventArgs e)
    {
      if (recordingManager.PumpPlaybackChunk()) return;

      BeginInvoke(() => StopPlayback(true));
    }

    private void PlaybackUiTimer_Tick(object? sender, EventArgs e)
    {
      if (!recordingManager.IsPlayingBack) return;

      UpdatePlaybackStatus();
      WaveformWidget.Invalidate();
    }

    private void UpdatePlaybackStatus()
    {
      TimeSpan elapsed = TimeSpan.FromSeconds(recordingManager.PlaybackPosition /
        (double)SdrConst.AUDIO_SAMPLING_RATE);
      TimeSpan total = TimeSpan.FromSeconds(recordingManager.SamplesInBuffer /
        (double)SdrConst.AUDIO_SAMPLING_RATE);
      int percent = recordingManager.SamplesInBuffer == 0 ? 0 :
        Math.Clamp((int)Math.Round(100.0 * recordingManager.PlaybackPosition /
          recordingManager.SamplesInBuffer), 0, 100);
      SetLocalizedStatus("Recorder.Playing",
        recordingManager.IsRecordingAudio ? UiLocalizationService.Get("Recorder.Audio") : "I/Q",
        elapsed.ToString(@"mm\:ss"), total.ToString(@"mm\:ss"), percent);
    }

    private void WaveformWidget_SeekRequested(object? sender, WaveformWidget.SeekRequestedEventArgs e)
    {
      if (!recordingManager.IsPlayingBack) return;

      playbackTimer?.Stop();
      bool ok = recordingManager.SeekPlaybackToPosition(e.Position);
      if (!ok)
      {
        StopPlayback(true);
        return;
      }

      // Seeking changes sample continuity even when playback remains active.
      // Rebuild the modem/framer to avoid splicing two unrelated WAV regions.
      if (!recordingManager.IsRecordingAudio)
      {
        ctx.TelemetryPanel?.SetIqReplayActive(false);
        ctx.TelemetryPanel?.SetIqReplayActive(true);
      }
      UpdatePlaybackStatus();
      WaveformWidget.Invalidate();
      playbackTimer?.Start();
    }




    //----------------------------------------------------------------------------------------------
    //                                        data in
    //----------------------------------------------------------------------------------------------
    internal void AddIqSamples(DataEventArgs<Complex32> e)
    {
      if (!recordingManager.AddIqSamples(e)) return;
      BeginInvoke(HandleBufferFull);
    }

    internal void AddAudioSamples(DataEventArgs<float> e)
    {
      if (!recordingManager.AddAudioSamples(e)) return;
      BeginInvoke(HandleBufferFull);
    }




    //----------------------------------------------------------------------------------------------
    //                                        read/write file
    //----------------------------------------------------------------------------------------------
    private void LoadRecording(string filename)
    {
      bool hasData = recordingManager.LoadRecording(filename);
      SetSaveButtonsEnabled(hasData);
      PlaybackBtn.Enabled = hasData;

      SetLocalizedStatus("Recorder.Loaded", Path.GetFileName(filename));
      Log.Information($"Recording loaded from {filename}");
      WaveformWidget.Invalidate();
    }

    private async void SaveRecordingWithDialog(string ext)
    {
      bool isMp3 = ext == "mp3";
      bool isIqWav = ext == "wav" && !recordingManager.IsRecordingAudio;
      bool isIfWav = ext == "wav" && recordingManager.IsRecordingAudio &&
        recordingManager.ActiveAudioSource == RecordingAudioSource.IfRaw;

      using var dialog = new SaveFileDialog();
      dialog.Filter = UiLocalizationService.Get(isMp3 ? "Recorder.FilterMp3"
        : isIqWav ? "Recorder.FilterIq"
        : isIfWav ? "Recorder.FilterIf" : "Recorder.FilterWav");
      dialog.DefaultExt = isIqWav ? "iq.wav" : isIfWav ? "if.wav" : ext;
      dialog.InitialDirectory = GetRecordingsPath();
      dialog.FileName = BuildRecordingFileName(ext, isIqWav);
      if (isIfWav) dialog.FileName = dialog.FileName[..^4] + ".if.wav";

      if (dialog.ShowDialog() != DialogResult.OK) return;

      string fileName = isIqWav ? EnsureIqWavExtension(dialog.FileName)
        : isIfWav ? EnsureIfWavExtension(dialog.FileName) : dialog.FileName;

      SetSaveButtonsEnabled(false);
      try
      {
        SetLocalizedStatus("Recorder.Saving", Path.GetFileName(fileName));
        await recordingManager.SaveRecordingAsync(fileName, isMp3);
        if (!IsDisposed)
          SetLocalizedStatus("Recorder.Saved", Path.GetFileName(fileName));
        Log.Information("Recording saved to {File}", fileName);
      }
      catch (Exception ex)
      {
        if (!IsDisposed)
          MessageBox.Show(UiLocalizationService.Format("Recorder.SaveError", ex.Message),
             UiLocalizationService.Get("Common.Error"),
            MessageBoxButtons.OK, MessageBoxIcon.Error);
        Log.Error(ex, "Error saving recording");
      }
      finally
      {
        if (!IsDisposed)
          SetSaveButtonsEnabled(recordingManager.HasData &&
            !recordingManager.IsRecording && !recordingManager.IsPlayingBack);
      }
    }

    private static string EnsureIfWavExtension(string name)
    {
      if (name.EndsWith(".if.wav", StringComparison.OrdinalIgnoreCase)) return name;
      return name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
        ? name[..^4] + ".if.wav" : name + ".if.wav";
    }

    private string EnsureIqWavExtension(string fileName)
    {
      if (fileName.EndsWith(".iq.wav", StringComparison.OrdinalIgnoreCase)) return fileName;
      if (fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        return fileName[..^4] + ".iq.wav";

      return fileName + ".iq.wav";
    }

    private string GetRecordingsPath()
    {
      string path = Path.Combine(Utils.GetUserDataFolder(), "Recordings");
      Directory.CreateDirectory(path);
      return path;
    }

    private string BuildRecordingFileName(string ext, bool isIqWav)
    {
      string? satelliteName = recordingManager.RecordingEvents.GetSingleSatelliteName();
      return RecordingManager.BuildRecordingFileName(RecordingStart, satelliteName, ext, isIqWav);
    }




    //----------------------------------------------------------------------------------------------
    //                                        widget
    //----------------------------------------------------------------------------------------------
    private void GainSlider_ValueChanged(object sender, EventArgs e)
    {
      double db = GainSlider.Value;
      toolTip1.SetToolTip(GainSlider, $"Gain {db:F0} dB");
      WaveformWidget.GainDb = (int)db;
      WaveformWidget.Invalidate();
    }

    private void RecordingTimer_Tick(object? sender, EventArgs e)
    {
      if (!recordingManager.IsRecording) return;

      RememberRecordingEvents();
      RefreshRecordingStatus();
      WaveformWidget.Invalidate();
    }

    internal void RememberRecordingEvents()
    {
      if (!recordingManager.RememberRecordingEvents()) return;
      WaveformWidget.Invalidate();
    }

    internal void RememberQsoSaved(string callsign)
    {
      if (!recordingManager.RememberQsoSaved(callsign)) return;
      WaveformWidget.Invalidate();
    }
  }
}
