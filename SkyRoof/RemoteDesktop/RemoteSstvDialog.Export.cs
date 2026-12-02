using SkyRoof.SSTV;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteSstvDialog
{
    private Task LoadTxAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return Task.CompletedTask;
        using var input = Image.FromFile(dialog.FileName);
        var next = new Bitmap(input);
        txImage?.Dispose();
        txImage = next;
        status.Text = $"TX source: {next.Width} × {next.Height}";
        return Task.CompletedTask;
    }

    private async Task ExportAsync()
    {
        if (txImage is null || modes.SelectedItem is not SstvTxModeProfile mode)
            throw new InvalidOperationException("Load an image and choose a mode.");
        using var dialog = new SaveFileDialog { Filter = "PCM WAV|*.wav", FileName = "SSTV.wav" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        using var bitmap = new Bitmap(txImage);
        var token = lifetime.Token;
        await Task.Run(() => SstvRgbWaveExporter.Export(bitmap, mode, dialog.FileName, token), token);
        if (!IsDisposed) status.Text = "Encoded WAV using the shared SSTV codec.";
    }
}
