using Google.Protobuf;
using Grpc.Core;
using NAudio.Wave;
using NAudio.MediaFoundation;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly TextBox replayOffset = new() { Width = 100, Text = "0" };
    private readonly CheckBox resumeStationRecording = new() { Text = "Resume after service restart", AutoSize = true };
    private readonly ComboBox recordKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 275 };
    private readonly Label recordStatus = new() { AutoSize = true, MaximumSize = new Size(750, 0) };
    private readonly ListBox recordFiles = new() { Width = 750, Height = 230 };
    private CancellationTokenSource? recordingSource, replaySource;
    private RemoteRecordingWriter? recordingWriter;
    private WaveOutEvent? filePlayback;
    private AudioFileReader? playbackFile;

    private TabPage CreateRecorderPage()
    {
        var page = new TabPage("RECORDER");
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, FlowDirection = FlowDirection.TopDown, Padding = new Padding(12) };
        recordKind.Items.AddRange(new object[] { "AF PCM16", "Telemetry CF32 IQ (48 kHz)", "Raw SDR CF32 IQ (native rate)" });
        recordKind.SelectedIndex = 0;
        layout.Controls.Add(Row(recordKind, ActionButton("RECORD WAV", RecordAsync), ActionButton("STOP RECORD", () => StopStream(recordingSource))));
        layout.Controls.Add(Row(ActionButton("START STATION RECORD", StartStationRecordAsync),
            ActionButton("STATION RECORD STATUS", StationRecordStatusAsync), ActionButton("STOP STATION RECORD", StopStationRecordAsync)));
        layout.Controls.Add(Row(resumeStationRecording));
        layout.Controls.Add(stationRecordStatus);
        AddStationRecordingControls(layout);
        layout.Controls.Add(recordStatus);
        layout.Controls.Add(recordFiles);
        layout.Controls.Add(Row(ActionButton("LOAD WAV", LoadRecordingAsync), ActionButton("PLAY AF", PlayRecordingAsync),
            ActionButton("STOP PLAY", StopFilePlaybackAsync), ActionButton("EXPORT MP3", ExportMp3Async)));
        layout.Controls.Add(Row("IQ channel offset (Hz)", replayOffset, ActionButton("REPLAY IQ TO DSP", ReplayIqAsync), ActionButton("STOP REPLAY", () => StopStream(replaySource))));
        AddOfflineAfControls(layout);
        layout.Controls.Add(Row("Recordings saved on this desktop or Station; gaps/epoch changes start a new WAV segment."));
        layout.Controls.Add(Row("IQ replay channelizes raw recordings to 48 kHz for the configured Station telemetry receiver, not TX."));
        layout.Controls.Add(Row("Raw SDR recording uses the native sample rate; lost IPC frames create segment gaps."));
        page.Controls.Add(layout);
        return page;
    }

    private string stationRecordingId = "";
    private readonly Label stationRecordStatus = new() { AutoSize = true, MaximumSize = new Size(750, 0) };
    private StationSignalKind SelectedRecordKind() => recordKind.SelectedIndex switch
    {
        1 => StationSignalKind.StationSignalIqCf32,
        2 => StationSignalKind.StationSignalRawIqCf32,
        _ => StationSignalKind.StationSignalRxAudio
    };
    private async Task StartStationRecordAsync() =>
        ShowStationRecording(await client.StartStationRecordingAsync(SelectedRecordKind(), lifetime.Token, resumeStationRecording.Checked));
    private async Task StationRecordStatusAsync() =>
        ShowStationRecording(await client.StationRecordingAsync(lifetime.Token));
    private async Task StopStationRecordAsync() =>
        ShowStationRecording(await client.StopStationRecordingAsync(lifetime.Token, stationRecordingId));
    private void ShowStationRecording(StationRecordingStatus value)
    {
        stationRecordingId = value.Id;
        if (!IsDisposed) stationRecordStatus.Text = $"Station · {value.Detail} · {value.DurationSeconds:F1} s · {value.Files.Count} files · {value.Discontinuities} gaps · resume {value.ResumeAfterRestart}";
    }

    private async Task RecordAsync()
    {
        if (recordingSource is not null) return;
        var kind = recordKind.SelectedIndex switch
        {
            1 => StationSignalKind.StationSignalIqCf32,
            2 => StationSignalKind.StationSignalRawIqCf32,
            _ => StationSignalKind.StationSignalRxAudio
        };
        bool iq = kind != StationSignalKind.StationSignalRxAudio;
        using var dialog = new SaveFileDialog { Filter = "Waveform|*.wav", FileName = $"skyroof-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{(iq ? "iq" : "af")}.wav" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        recordingSource = source;
        using var writer = new RemoteRecordingWriter(dialog.FileName, iq);
        recordingWriter = writer;
        recordStatus.Text = "Waiting for actual samples...";
        try
        {
            using var call = client.Subscribe(kind, source.Token);
            while (await call.ResponseStream.MoveNext(source.Token))
            {
                writer.Accept(call.ResponseStream.Current);
                if (!IsDisposed) recordStatus.Text = $"{writer.DurationSeconds:F1} s · {writer.Files.Count} files · {writer.Discontinuities} gaps";
            }
        }
        catch (RpcException error) when (source.IsCancellationRequested && error.StatusCode == StatusCode.Cancelled)
        { recordStatus.Text = "Recording stopped."; }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        { recordStatus.Text = "Recording stopped."; }
        finally
        {
            recordingSource = null; recordingWriter = null;
            if (!IsDisposed)
            {
                foreach (var path in writer.Files) recordFiles.Items.Add(path);
                recordStatus.Text = $"Saved {writer.Samples} samples · {writer.Files.Count} files · {writer.Discontinuities} gaps";
            }
        }
    }

    private Task LoadRecordingAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Waveform|*.wav" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            recordFiles.Items.Add(dialog.FileName);
            recordFiles.SelectedIndex = recordFiles.Items.Count - 1;
        }
        return Task.CompletedTask;
    }

    private string SelectedRecording() => recordFiles.SelectedItem as string ?? throw new InvalidOperationException("Select a recording.");
    private static bool IsIq(WaveFormat format) => format.Encoding == WaveFormatEncoding.IeeeFloat && format.Channels == 2 && format.BitsPerSample == 32;

    private Task PlayRecordingAsync()
    {
        string path = SelectedRecording();
        using var header = new WaveFileReader(path);
        if (IsIq(header.WaveFormat)) throw new InvalidOperationException("Use IQ replay for a CF32 I/Q recording.");
        StopFilePlayback();
        playbackFile = new AudioFileReader(path);
        filePlayback = new WaveOutEvent();
        filePlayback.Init(playbackFile);
        filePlayback.Play();
        recordStatus.Text = "Playing " + Path.GetFileName(path);
        return Task.CompletedTask;
    }

    private Task StopFilePlaybackAsync() { StopFilePlayback(); return Task.CompletedTask; }
    private void StopFilePlayback()
    {
        filePlayback?.Dispose(); filePlayback = null;
        playbackFile?.Dispose(); playbackFile = null;
    }

    private async Task ExportMp3Async()
    {
        string path = SelectedRecording();
        using var dialog = new SaveFileDialog { Filter = "MP3|*.mp3", FileName = Path.GetFileNameWithoutExtension(path) + ".mp3" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await Task.Run(() =>
        {
            using var reader = new WaveFileReader(path);
            if (IsIq(reader.WaveFormat)) throw new InvalidOperationException("I/Q cannot be exported as MP3.");
            using var resampled = new MediaFoundationResampler(reader, 16000) { ResamplerQuality = 60 };
            MediaFoundationEncoder.EncodeToMp3(resampled, dialog.FileName, 24000);
        });
        recordStatus.Text = "MP3 exported.";
    }

    private async Task ReplayIqAsync()
    {
        if (replaySource is not null) return;
        using var reader = new WaveFileReader(SelectedRecording());
        if (!IsIq(reader.WaveFormat) || reader.WaveFormat.SampleRate < 48000)
            throw new InvalidDataException("IQ replay requires stereo IEEE float WAV at 48 kHz or higher.");
        int rate = reader.WaveFormat.SampleRate;
        double offset = double.Parse(replayOffset.Text, System.Globalization.CultureInfo.InvariantCulture);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        replaySource = source;
        try
        {
            var receipt = await Task.Run(() => client.ReplayIqAsync(reader, source.Token, rate, offset), source.Token);
            recordStatus.Text = $"DSP accepted {receipt.Samples} complex samples.";
        }
        finally { replaySource = null; }
    }
}
