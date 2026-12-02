using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private LogbookBackup? localBackup;
    private readonly Label logbookSource = new() { AutoSize = true, Text = "Station live log" };

    private void AddLogbookBackupControls(FlowLayoutPanel fields) =>
        fields.Controls.Add(Row(logbookSource, ActionButton("SYNC LOCAL BACKUP", SyncLocalBackupAsync),
            ActionButton("OPEN LOCAL BACKUP", OpenLocalBackupAsync), ActionButton("USE LIVE LOG", UseLiveLogAsync)));

    private async Task SyncLocalBackupAsync()
    {
        if (qsoBusy) return;
        using var folder = new FolderBrowserDialog { Description = "Choose a folder for this Station's persistent logbook replica" };
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        qsoBusy = true;
        try
        {
            var identity = await client.SyncQsoAsync(new QsoSyncRequest { Limit = 1 }, lifetime.Token);
            var backup = await Task.Run(() => new LogbookBackup(folder.SelectedPath, identity.DatabaseId), lifetime.Token);
            var progress = new Progress<long>(revision => { if (!IsDisposed) qsoStatus.Text = $"Backup revision {revision}"; });
            long end = await backup.SynchronizeAsync(client, progress, lifetime.Token);
            qsoStatus.Text = $"Local backup synchronized through revision {end} · {backup.FilePath}";
        }
        finally { qsoBusy = false; }
    }

    private async Task OpenLocalBackupAsync()
    {
        if (qsoBusy) return;
        using var dialog = new OpenFileDialog { Filter = "SkyRoof logbook backup|*.skyroof-log.db" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        localBackup = await Task.Run(() => LogbookBackup.OpenExisting(dialog.FileName), lifetime.Token);
        logbookSource.Text = "Local backup search · Save/Import/Export use Station";
        await QueryQsoAsync(true);
    }

    private async Task UseLiveLogAsync()
    {
        if (qsoBusy) return;
        localBackup = null;
        logbookSource.Text = "Station live log";
        await QueryQsoAsync(true);
    }
}
