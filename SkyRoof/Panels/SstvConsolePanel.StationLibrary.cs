using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private void OpenStationSstvLibrary()
    {
        if (station is not { } client) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stationLifetime.Token);
        using var dialog = new Form { Text = "Station SSTV library", Width = 560, Height = 320,
            StartPosition = FormStartPosition.CenterParent };
        var name = new TextBox { Width = 400, Text = (templateBox.SelectedItem as SstvUserTemplate)?.Name ?? "SSTV" };
        var entries = new ComboBox { Width = 400, DropDownStyle = ComboBoxStyle.DropDownList };
        var status = new Label { AutoSize = true, MaximumSize = new Size(490, 0) };
        var reload = new Button { Text = "Refresh", AutoSize = true };
        var save = new Button { Text = "Save current draft", AutoSize = true };
        var load = new Button { Text = "Load into editor", AutoSize = true };
        var delete = new Button { Text = "Delete entry", AutoSize = true };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        var actions = new FlowLayoutPanel { AutoSize = true };
        actions.Controls.AddRange(new Control[] { reload, save, load, delete });
        panel.Controls.AddRange(new Control[] { new Label { Text = "Shared across Station Desktop and Web", AutoSize = true },
            name, entries, actions, status });
        dialog.Controls.Add(panel);
        dialog.FormClosed += (_, _) => lifetime.Cancel();

        async Task RefreshAsync()
        {
            var result = await client.ListSstvLibraryAsync(lifetime.Token);
            if (dialog.IsDisposed) return;
            entries.DataSource = result.Entries.ToArray();
            entries.DisplayMember = nameof(SstvLibraryEntry.Name);
        }
        async Task RunAsync(Func<Task> action)
        {
            actions.Enabled = false;
            try { await action(); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) { if (!dialog.IsDisposed) status.Text = error.Message; }
            finally { if (!dialog.IsDisposed) actions.Enabled = true; }
        }
        reload.Click += async (_, _) => await RunAsync(RefreshAsync);
        save.Click += async (_, _) => await RunAsync(async () =>
        {
            await client.SaveSstvLibraryAsync(CaptureExchangeDraft(name.Text.Trim()).Serialize(), lifetime.Token);
            await RefreshAsync();
            if (!dialog.IsDisposed) status.Text = "Draft saved to Station. No TX requested.";
        });
        load.Click += async (_, _) => await RunAsync(async () =>
        {
            if (entries.SelectedItem is not SstvLibraryEntry selected) return;
            var result = await client.GetSstvLibraryAsync(selected.Id, lifetime.Token);
            if (dialog.IsDisposed) return;
            ApplyExchangeDraft(SstvExchange.Parse(result.ExchangeJson.Span));
            status.Text = "Loaded into editor. No TX requested.";
        });
        delete.Click += async (_, _) => await RunAsync(async () =>
        {
            if (entries.SelectedItem is not SstvLibraryEntry selected) return;
            if (MessageBox.Show(dialog, "Delete " + selected.Name + " from shared Station library?", "SSTV",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await client.DeleteSstvLibraryAsync(selected.Id, lifetime.Token);
            await RefreshAsync();
        });
        dialog.Shown += async (_, _) => await RunAsync(RefreshAsync);
        dialog.ShowDialog(this);
    }
}
