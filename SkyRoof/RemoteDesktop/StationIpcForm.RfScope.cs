using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly IcomLanSpectrumView nativeRfScope = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly CheckBox gpuScope = new() { Text = "GPU scope", Checked = true, AutoSize = true };
    private ulong? scopeEpoch;
    private long scopeLoss;
    private (long Hz, bool Rit)? pendingScopeTune;
    private bool scopeTuning;

    private Control CreateScopeControls()
    {
        var peak = new CheckBox { Text = "Peak", AutoSize = true };
        var hold = new CheckBox { Text = "Hold", AutoSize = true };
        var waterfall = new CheckBox { Text = "Waterfall", Checked = true, AutoSize = true };
        var zoom = new ComboBox { Width = 65, DropDownStyle = ComboBoxStyle.DropDownList };
        zoom.Items.AddRange([1, 2, 4, 8, 16]);
        zoom.SelectedIndex = 0;
        gpuScope.CheckedChanged += (_, _) => nativeRfScope.SetGpuWaterfall(gpuScope.Checked);
        peak.CheckedChanged += (_, _) => nativeRfScope.SetPeakHold(peak.Checked);
        hold.CheckedChanged += (_, _) => nativeRfScope.SetHold(hold.Checked);
        waterfall.CheckedChanged += (_, _) => nativeRfScope.SetWaterfallVisible(waterfall.Checked);
        zoom.SelectedIndexChanged += (_, _) =>
        {
            if (zoom.SelectedItem is int value) nativeRfScope.SetZoomFactor(value);
        };
        nativeRfScope.ZoomChanged += value =>
        {
            if (!Equals(zoom.SelectedItem, value) && zoom.Items.Contains(value)) zoom.SelectedItem = value;
        };
        nativeRfScope.TuneFrequencyRequested += async (hz, rit) =>
        {
            pendingScopeTune = (hz, rit);
            if (scopeTuning) return;
            await RunAsync(DrainScopeTuneAsync);
        };
        var display = new ComboBox { Width = 100, DropDownStyle = ComboBoxStyle.DropDownList };
        IcomScope3DMenu.RefreshModes(display, nativeRfScope.DisplayMode);
        bool changingLanguage = false;
        display.SelectedIndexChanged += (_, _) =>
        {
            if (changingLanguage || display.SelectedIndex < 0) return;
            var mode = (IcomScopeDisplayMode)display.SelectedIndex;
            if (mode != IcomScopeDisplayMode.Classic) gpuScope.Checked = true;
            nativeRfScope.SetDisplayMode(mode);
        };
        UiLocalizationService.Bind(display, () =>
        {
            changingLanguage = true;
            try { IcomScope3DMenu.RefreshModes(display, nativeRfScope.DisplayMode); }
            finally { changingLanguage = false; }
        });
        var more = new Button { Text = "MORE", AutoSize = true };
        var menu = new ContextMenuStrip();
        more.Disposed += (_, _) => menu.Dispose();
        more.Click += (_, _) =>
        {
            foreach (ToolStripItem item in menu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
            menu.Items.Clear();
            IcomScope3DMenu.Populate(menu.Items, nativeRfScope.Camera3D, value => nativeRfScope.SetCamera3D(value));
            menu.Items.Add(nativeRfScope.ReviewFrozen ? SettingsLanguage.Text("返回实时频谱", "Return to live") :
                SettingsLanguage.Text("冻结观察（继续采集）", "Freeze view (keep capture)"), null,
                (_, _) => nativeRfScope.SetReviewFrozen(!nativeRfScope.ReviewFrozen));
            menu.Show(more, new Point(0, more.Height));
        };
        UiLocalizationService.Bind(more, () => more.Text = SettingsLanguage.Text("更多", "MORE"));
        return Row(gpuScope, peak, hold, waterfall, "Zoom", zoom, display, more,
            ActionButton("RADIO PARAMETERS", OpenRadioParametersAsync), ActionButton("RESET RF SCOPE", () => { nativeRfScope.Clear(); nativeRfScope.ResetZoom(); return Task.CompletedTask; }));
    }

    private void SelectScope(StationSignalKind kind)
    {
        bool rf = kind != StationSignalKind.StationSignalAfSpectrum;
        scopeEpoch = null;
        nativeRfScope.Clear();
        spectrumView.Visible = !rf;
        nativeRfScope.Visible = rf;
        if (rf) nativeRfScope.SetGpuWaterfall(gpuScope.Checked);
    }

    private void AcceptScope(StationSignalKind kind, StationSignalFrame frame)
    {
        if (kind == StationSignalKind.StationSignalAfSpectrum)
        {
            spectrumView.Accept(kind, frame);
            return;
        }
        if (RemoteRfScopeAdapter.Decode(kind, frame) is not { } decoded) return;
        if (scopeEpoch != frame.Epoch || scopeLoss != frame.LostFrames)
            nativeRfScope.Clear();
        scopeEpoch = frame.Epoch;
        scopeLoss = frame.LostFrames;
        nativeRfScope.PushFrame(decoded);
    }

    private void UpdateScopeOverlay(DeviceSnapshot snapshot) =>
        nativeRfScope.SetTuningOverlay(snapshot.RxFrequencyHz, ScopeMode(snapshot.RxMode),
            snapshot.TxFrequencyHz, ScopeMode(snapshot.TxMode));

    private static Slicer.Mode? ScopeMode(string mode)
    {
        string name = mode.EndsWith("-D", StringComparison.OrdinalIgnoreCase) ? mode[..^2] : mode;
        return Enum.TryParse<Slicer.Mode>(name, true, out var result) && Enum.IsDefined(result) ? result : null;
    }

    private async Task DrainScopeTuneAsync()
    {
        scopeTuning = true;
        try
        {
            while (pendingScopeTune is { } next && !lifetime.IsCancellationRequested)
            {
                pendingScopeTune = null;
                if (next.Rit)
                {
                    var current = await client.TrackingAsync(lifetime.Token);
                    if (current.Running && current.ActiveRadioLink is { } link && current.Latest is { } latest)
                        ShowTrackingJob(await client.TuneTrackingAsync(new TrackingJobTune
                        { JobId = current.JobId, RitHz = link.RitHz + next.Hz - latest.RxHz }, lifetime.Token));
                    else status.Text = "RIT: waiting for active satellite RadioLink readback.";
                }
                else ShowRadio(await client.SetRadioAsync(DeviceOperation.DeviceRxFrequency, next.Hz, "", lifetime.Token));
            }
        }
        finally { scopeTuning = false; }
    }
}
