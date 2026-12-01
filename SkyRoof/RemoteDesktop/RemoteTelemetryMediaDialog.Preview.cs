using NAudio.Wave;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteTelemetryMediaDialog
{
    private async Task PreviewAsync()
    {
        var product = Selected();
        ClearPreview();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var bytes = await media.ReadAsync(product, timeout.Token);
        if (IsDisposed) return;
        loaded = product;
        payload = bytes;
        if (product.Format is "jpg" or "png")
        {
            using var input = new MemoryStream(bytes);
            using var image = Image.FromStream(input);
            picture.Image = new Bitmap(image);
        }
        else if (product.Format == "wav")
        {
            audio = new WaveFileReader(new MemoryStream(bytes));
            output = new WaveOutEvent();
            output.Init(audio);
            output.Play();
        }
        else
        {
            text.Visible = true;
            text.Text = System.Text.Encoding.UTF8.GetString(bytes);
        }
        status.Text = $"{product} · {bytes.Length:N0} bytes";
    }

    private async Task SaveAsync()
    {
        var product = Selected();
        using var dialog = new SaveFileDialog { FileName = $"{product.Id:N}.{product.Format}", Filter = "Media product|*." + product.Format };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var bytes = loaded == product && payload is not null ? payload : await media.ReadAsync(product, timeout.Token);
        await File.WriteAllBytesAsync(dialog.FileName, bytes, timeout.Token);
        if (!IsDisposed) status.Text = $"Saved {bytes.Length:N0} bytes.";
    }

    private Task StopAudioAsync() { StopAudio(); return Task.CompletedTask; }

    private void StopAudio()
    {
        output?.Dispose();
        output = null;
        audio?.Dispose();
        audio = null;
    }

    private void ClearPreview()
    {
        StopAudio();
        picture.Image?.Dispose();
        picture.Image = null;
        text.Clear();
        text.Visible = false;
        loaded = null;
        payload = null;
    }
}
