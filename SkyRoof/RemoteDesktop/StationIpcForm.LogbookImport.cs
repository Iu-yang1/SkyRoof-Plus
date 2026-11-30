namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private async Task ImportQsoAsync()
    {
        if (qsoBusy) return;
        using var dialog = new OpenFileDialog { Filter = "ADIF|*.adi;*.adif|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        qsoBusy = true;
        int committed = 0;
        try
        {
            string text = await File.ReadAllTextAsync(dialog.FileName, lifetime.Token);
            qsoStatus.Text = "Importing ADIF into Station…";
            var result = await client.ImportAdifDocumentAsync(new SkyRoof.Remote.Ipc.QsoImportRequest
            {
                Content = text, FallbackStationCall = QsoField("MY CALL")
            }, lifetime.Token);
            committed = result.Count;
            qsoStatus.Text = $"Import confirmed {committed} records (including existing identical records).";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Grpc.Core.RpcException or OperationCanceledException)
        {
            qsoStatus.Text = $"Import receipt not confirmed ({committed} acknowledged). Retrying the same file is idempotent. {error.Message}";
            throw;
        }
        finally { qsoBusy = false; }
    }
}
