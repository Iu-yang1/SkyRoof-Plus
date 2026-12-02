namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteTelemetryMediaDialog
{
    private async Task RefreshLatestAsync()
    {
        var prior = loaded;
        await LoadAsync(false);
        if (IsDisposed || prior is null || prior.Format is not ("jpg" or "png")) return;
        if (products.SelectedItem is DesktopTelemetryProduct current &&
            current.Id == prior.Id && current.Revision > prior.Revision)
            await PreviewAsync();
    }

    private void ApplyCatalog(DesktopTelemetryPage page, bool preserveSelection)
    {
        var selected = preserveSelection ? products.SelectedItem as DesktopTelemetryProduct : null;
        next = page.Next;
        if (!products.Items.Cast<DesktopTelemetryProduct>().SequenceEqual(page.Items))
        {
            updatingCatalog = true;
            try
            {
                products.BeginUpdate();
                products.Items.Clear();
                products.Items.AddRange(page.Items.Cast<object>().ToArray());
                var index = selected is null ? -1 : Array.FindIndex(page.Items, item => item.Id == selected.Id);
                products.SelectedIndex = index >= 0 ? index : page.Items.Length > 0 ? 0 : -1;
            }
            finally { products.EndUpdate(); updatingCatalog = false; }
        }
        if (loaded is not null && (products.SelectedItem is not DesktopTelemetryProduct current || current.Id != loaded.Id))
            ClearPreview();
        status.Text = $"{products.Items.Count} products · {(next is null ? "last page" : "older products available")}";
    }
}
