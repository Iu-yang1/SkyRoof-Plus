using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private QsoRecord? qsoEditOriginal;
    private readonly Label qsoEditLabel = new() { Text = "New QSO", AutoSize = true };
    private readonly TextBox qslSent = new() { Width = 40 };
    private readonly TextBox qslReceived = new() { Width = 40 };

    private void AddQsoEditControls(FlowLayoutPanel fields) =>
        fields.Controls.Add(Row(qsoEditLabel, "QSL sent", qslSent, "QSL received", qslReceived,
            ActionButton("EDIT SELECTED QSO", EditSelectedQsoAsync),
            ActionButton("DELETE SELECTED QSO", DeleteSelectedQsoAsync)));

    private QsoRecord SelectedQso() => qsoList.SelectedItems.Count == 1 &&
        qsoList.SelectedItems[0].Tag is QsoRecord record ? record :
        throw new InvalidOperationException("Select one logbook record.");

    private Task EditSelectedQsoAsync()
    {
        if (qsoBusy) return Task.CompletedTask;
        var q = SelectedQso();
        qsoEditOriginal = q.Clone();
        qsoId = q.Id;
        qsoUtc.Value = DateTimeOffset.FromUnixTimeMilliseconds(q.UtcMilliseconds).UtcDateTime;
        var fields = new Dictionary<string, string>
        {
            ["MY CALL"] = q.StationCall, ["MY GRID"] = q.MyGrid, ["CALL"] = q.Call, ["GRID"] = q.Grid,
            ["BAND"] = q.Band, ["MODE"] = q.Mode, ["SUBMODE"] = q.Submode, ["SAT"] = q.Satellite,
            ["TX Hz"] = q.TxHz.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RX Hz"] = q.RxHz.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PROP"] = q.Propagation, ["SENT"] = q.Sent, ["RCVD"] = q.Received,
            ["NAME"] = q.Name, ["STATE"] = q.State, ["NOTES"] = q.Notes
        };
        foreach (var field in fields) qsoFields[field.Key].Text = field.Value;
        qslSent.Text = q.ExtraAdifFields.TryGetValue("QSL_SENT", out var sent) ? sent : "";
        qslReceived.Text = q.ExtraAdifFields.TryGetValue("QSL_RCVD", out var received) ? received : "";
        qsoEditLabel.Text = "Editing " + q.Call + " · SAVE QSO commits changes";
        return Task.CompletedTask;
    }

    private void ApplyQslFields(QsoRecord draft)
    {
        if (qsoEditOriginal is { } original)
        {
            foreach (var field in original.ExtraAdifFields) draft.ExtraAdifFields.Add(field.Key, field.Value);
            foreach (var field in original.ExtraAdifTypes) draft.ExtraAdifTypes.Add(field.Key, field.Value);
            if (draft.UtcMilliseconds / 1000 == original.UtcMilliseconds / 1000)
                draft.UtcMilliseconds = original.UtcMilliseconds;
        }
        SetQsl(draft, "QSL_SENT", qslSent.Text, "YNRQI");
        SetQsl(draft, "QSL_RCVD", qslReceived.Text, "YNRIV");
    }

    private static void SetQsl(QsoRecord record, string field, string text, string valid)
    {
        string value = text.Trim().ToUpperInvariant();
        if (value.Length == 0)
        { record.ExtraAdifFields.Remove(field); record.ExtraAdifTypes.Remove(field); }
        else
        {
            if (value.Length != 1 || !valid.Contains(value, StringComparison.Ordinal))
                throw new InvalidDataException("Invalid " + field + " status.");
            record.ExtraAdifFields[field] = value;
        }
    }

    private async Task DeleteSelectedQsoAsync()
    {
        if (qsoBusy) return;
        var original = SelectedQso();
        if (MessageBox.Show(this, "Delete " + original.Call + " from the Station logbook?", "Delete QSO",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        qsoBusy = true;
        try
        {
            await client.MutateQsoAsync(new QsoMutationRequest { Expected = original, Delete = true }, lifetime.Token);
            reconcileLocal.Text = original.Id;
            await NewQsoAsync();
        }
        finally { qsoBusy = false; }
        await QueryQsoAsync(true);
    }
}
