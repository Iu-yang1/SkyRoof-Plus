using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly TextBox reconcileLocal = new() { Width = 230 };
    private readonly TextBox reconcileRemote = new() { Width = 90 };
    private readonly NumericUpDown reconcileProfile = new() { Minimum = 1, Maximum = int.MaxValue, Value = 1, Width = 80 };

    private void AddReconcileControls(FlowLayoutPanel fields)
    {
        fields.Controls.Add(Row("Wavelog profile", reconcileProfile, "Station QSO ID", reconcileLocal,
            ActionButton("USE SELECTED", () => { reconcileLocal.Text = SelectedQso().Id; return Task.CompletedTask; })));
        fields.Controls.Add(Row(ActionButton("PREVIEW HISTORY PAGE", () => BatchReconcileAsync(true)), ActionButton("MERGE HISTORY PAGE", () => BatchReconcileAsync(false))));
        fields.Controls.Add(Row("Remote ID (optional)", reconcileRemote,
            ActionButton("PREVIEW", () => ReconcileAsync("preview")),
            ActionButton("MERGE", () => ReconcileAsync("merge")),
            ActionButton("PREFER STATION", () => ReconcileAsync("local")),
            ActionButton("PREFER WAVELOG", () => ReconcileAsync("remote"))));
    }

    private async Task BatchReconcileAsync(bool preview)
    {
        if (qsoBusy) return;
        qsoBusy = true;
        try
        {
            var reply = await client.ReconcileBatchAsync(new ExternalBatchRequest { ProfileId = (int)reconcileProfile.Value, Limit = 10, Preview = preview }, lifetime.Token);
            string rows = string.Join(Environment.NewLine, reply.Entries.Select(e => $"{e.LocalId} · {e.Reconciliation?.State} · {e.Error}"));
            qsoStatus.Text = $"{reply.Entries.Count} reviewed · {(reply.HasMore ? "more" : "cycle complete")}";
            if (!IsDisposed) MessageBox.Show(this, qsoStatus.Text + Environment.NewLine + rows, "Wavelog history");
        }
        finally { qsoBusy = false; }
        if (!preview) await QueryQsoAsync(true);
    }

    private async Task ReconcileAsync(string resolution)
    {
        if (qsoBusy) return;
        string localId = reconcileLocal.Text.Trim();
        if (localId.Length == 0) localId = SelectedQso().Id;
        long remoteId = reconcileRemote.Text.Trim().Length == 0 ? 0 :
            long.Parse(reconcileRemote.Text, System.Globalization.CultureInfo.InvariantCulture);
        qsoBusy = true;
        try
        {
            var result = await client.ReconcileExternalAsync(new ExternalReconcileRequest
            {
                ProfileId = (int)reconcileProfile.Value, LocalId = localId,
                RemoteId = remoteId, Resolution = resolution
            }, lifetime.Token);
            reconcileLocal.Text = localId;
            reconcileRemote.Text = result.RemoteId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            qsoStatus.Text = result.State + " · " + result.Detail;
            string differences = string.Join(Environment.NewLine, result.Differences.Select(d =>
                (d.Conflict ? "CONFLICT " : "") + d.Field + ": Station [" + d.LocalValue + "] / Wavelog [" + d.RemoteValue + "]"));
            if (!IsDisposed) MessageBox.Show(this, qsoStatus.Text + Environment.NewLine + differences, "Wavelog reconciliation");
        }
        finally { qsoBusy = false; }
        if (resolution != "preview") await QueryQsoAsync(true);
    }
}
