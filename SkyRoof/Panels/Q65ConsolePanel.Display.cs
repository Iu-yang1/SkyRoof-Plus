using SkyRoof.Remote.Dsp;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private sealed record TransmissionEntry(DateTimeOffset Utc, string Text);
    private sealed record DecodeEntry(DateTimeOffset Utc, int Seconds, Q65Decode Row);

    private void RecordTransmission(long slot, int seconds, string text, float hz)
    {
        if (closed) return;
        var utc = DateTimeOffset.FromUnixTimeSeconds(slot * seconds);
        int n = rxMessages.Rows.Add(utc.ToString("HH:mm:ss"), "TX", "", hz.ToString("F1"), "", text, "TX");
        rxMessages.Rows[n].Tag = new TransmissionEntry(utc, text);
        ColorRow(rxMessages.Rows[n], text, true);
        ArchiveMessage(utc, "TX", hz, text);
        TrimAndScroll(rxMessages);
    }

    private void EraseDecodes() { decoded.Rows.Clear(); rxMessages.Rows.Clear(); }
    private void ClearAverage() => session.Receiver?.ClearAverage();

    // The receiver already uses a 4 Hz association for same-message candidates.
    // Prefer a current-period decode over its averaged duplicate; never merge
    // distinct messages or signals farther apart, or discard AVG-only decodes.
    internal static Q65Decode[] DistinctDisplayRows(IEnumerable<Q65Decode> rows)
    {
        var result = new List<Q65Decode>();
        foreach (var row in rows.OrderBy(row => row.Averaged).ThenByDescending(row => row.SnrDb))
            if (!result.Any(existing => existing.Text == row.Text &&
                Math.Abs(existing.FrequencyHz - row.FrequencyHz) <= 4))
                result.Add(row);
        return result.ToArray();
    }

    internal static bool InRxFrequencyWindow(float hz, int center, int toleranceHz) =>
        Math.Abs(hz - center) <= toleranceHz;

    private void AddDecode(DateTimeOffset utc, int seconds, Q65Decode row)
    {
        var entry = new DecodeEntry(utc, seconds, row);
        AppendDecode(decoded, entry);
        if (InRxFrequencyWindow(row.FrequencyHz, (int)rxHz.Value, (int)tolerance.Value))
            AppendDecode(rxMessages, entry);
        ArchiveMessage(utc, row.Averaged ? "AVG" : "RX", row.FrequencyHz, row.Text);
    }

    private void AppendDecode(DataGridView grid, DecodeEntry entry)
    {
        var row = entry.Row;
        int index = grid.Rows.Add(entry.Utc.ToString("HH:mm:ss"), row.SnrDb.ToString("F1"), row.DtSeconds.ToString("F2"),
            row.FrequencyHz.ToString("F1"), row.ApUsed switch { true => row.ApType == 0 ? "AP" : "AP" + row.ApType, false => "BP", _ => "—" }, row.Text,
            row.Averaged ? "AVG" : "RX");
        grid.Rows[index].Tag = entry;
        ColorRow(grid.Rows[index], row.Text, false);
        grid.Rows[index].Cells[4].ToolTipText = row.ApUsed switch
        {
            true => row.ApType == 0 ? T("ApUsedUnknownSubtype") : row.ApType.ToString(),
            false => T("BlindDecode"),
            _ => T("ApUnavailable")
        };
        if (row.SyncScore.HasValue || row.SyncCv.HasValue)
            grid.Rows[index].Cells[5].ToolTipText = $"Sync score: {row.SyncScore?.ToString("F3") ?? "—"}; CV: {row.SyncCv?.ToString("F3") ?? "—"}";
        TrimAndScroll(grid);
    }

    private static void TrimAndScroll(DataGridView grid)
    {
        while (grid.Rows.Count > 1000) grid.Rows.RemoveAt(0);
        if (grid.Rows.Count != 0) grid.FirstDisplayedScrollingRowIndex = grid.Rows.Count - 1;
    }

    private void SelectDecode(DataGridView grid, int index)
    {
        if (index < 0 || grid.Rows[index].Tag is not DecodeEntry entry) return;
        var row = entry.Row;
        ctx.Q65WideGraphPanel?.HighlightDecode(entry.Utc, entry.Seconds, row.FrequencyHz, row.Text);
        var selection = Q65DecodeSelection.From(row, ctx.Settings.User.Call, entry.Utc.ToUnixTimeSeconds() / entry.Seconds);
        if (selection == null) return;
        bool samePeer = string.Equals(dxCall.Text.Trim(), selection.Peer, StringComparison.OrdinalIgnoreCase);
        if (session.State.TransmissionActive && !samePeer) return;
        if (session.State.AutomaticExchangeActive) auto.Checked = false;
        dxCall.Text = selection.Peer;
        if (selection.Grid is { } gridValue) dxGrid.Text = gridValue;
        else if (!samePeer) dxGrid.Clear();
        rxHz.Value = Math.Clamp((decimal)row.FrequencyHz, rxHz.Minimum, rxHz.Maximum);
        // Selecting an activity row also brings that message into the QSO history.
        if (!rxMessages.Rows.Cast<DataGridViewRow>().Any(item => Equals(item.Tag, entry)))
            AppendDecode(rxMessages, entry);
        report.Value = Math.Clamp((decimal)Math.Round(row.SnrDb), report.Minimum, report.Maximum);
        if (!session.State.TransmissionActive) odd.Checked = selection.OddTransmit;
        selectedContact = selection.InitialContact;
        RefreshGeneratedMessages();
        nextTx[selection.NextMessage].Checked = true;
        message.Text = txMessages[selection.NextMessage].Text;
        if (ctx.Settings.Q65Console.AutoEnableOnSelect && !session.State.TransmissionActive) _ = SendAsync(automatic: auto.Checked);
    }

    internal void SetGraphFrequency(int hz, Keys modifiers)
    {
        if ((modifiers & Keys.Shift) != 0 || (modifiers & Keys.Control) != 0)
            txHz.Value = Math.Clamp(hz, (int)txHz.Minimum, (int)txHz.Maximum);
        if ((modifiers & Keys.Shift) == 0 || (modifiers & Keys.Control) != 0)
            rxHz.Value = Math.Clamp(hz, (int)rxHz.Minimum, (int)rxHz.Maximum);
    }

    private void OpenWideGraph()
    {
        if (ctx.Q65WideGraphPanel == null)
            ctx.Presentation.ShowFloatingPanel(new Q65WideGraphPanel(ctx));
        else ctx.Q65WideGraphPanel?.Activate();
    }

    private void OpenAstronomy()
    {
        if (ctx.Q65AstronomicalDataPanel == null)
            ctx.Presentation.ShowFloatingPanel(new Q65AstronomicalDataPanel(ctx));
        else ctx.Q65AstronomicalDataPanel?.Activate();
    }

    private void UpdateTimeBar()
    {
        var utc = DateTimeOffset.UtcNow;
        int seconds = int.TryParse(period.Text, out int value) ? value : 60;
        if (lastTheme != Theme.Mode) ApplyMessageTheme();
        bandLabel.Text = Q65LogBand.FromHz((long)(rfMHz.Value * 1_000_000));
        timeBar.Maximum = seconds;
        int progress = (int)(utc.ToUnixTimeSeconds() % seconds);
        timeBar.Value = progress;
        utcClock.Text = $"{utc:HH:mm:ss} UTC · {progress}/{seconds} s · −{seconds - progress} s" + (armedUtc is { } target ? $" · TX {target:HH:mm:ss}" : "");
    }

}
