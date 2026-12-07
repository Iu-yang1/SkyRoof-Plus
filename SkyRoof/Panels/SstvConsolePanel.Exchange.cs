using System;
using System.Drawing;
using System.IO;
using System.Linq;
using VE3NEA.SkySSTV;
using System.Drawing.Imaging;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private Button ExchangeButton(string label, Action action)
    {
        var button = new Button { Text = label, AutoSize = true, Height = 30 };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, "SSTV exchange", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        return button;
    }

    private SstvExchangeTemplate CaptureExchangeTemplate()
    {
        var mode = modeBox.SelectedItem as SstvTxModeProfile
            ?? throw new InvalidOperationException("Select an SSTV mode.");
        string style = templateBox.SelectedItem is SstvUserTemplate saved
            ? saved.Style : templateBox.SelectedItem?.ToString() ?? "经典呼号";
        var layers = Enumerable.Range(0, MaxTextLayers).Select(index =>
        {
            var layout = index < TextLayerCount ? GetTextLayer(index).Normalized() : SstvTextLayer.CustomDefault;
            return new SstvExchangeCaption(index < TextLayerCount ? GetCaptionText(index) : "",
                layout.X * 100, layout.Y * 100, layout.SizePercent, $"#{layout.ColorArgb & 0xffffff:x6}", (layout.ColorArgb >> 24) & 255);
        }).ToArray();
        return new(mode.Name, layers, StationIdCallsign, txCwId.Checked, txFskId.Checked, style, graphicsLayers.ToArray());
    }

    private void ExportExchange()
    {
        using var dialog = new SaveFileDialog { Filter = "SSTV exchange|*.sstv.json", FileName = "skyroof.sstv.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        CaptureExchangeDraft((templateBox.SelectedItem as SstvUserTemplate)?.Name ?? "SSTV").Write(dialog.FileName);
        txStatus.Text = "SSTV exchange saved; no transmit requested.";
    }

    private SstvExchange CaptureExchangeDraft(string name)
    {
        SstvExchangePicture? picture = null;
        if (txBase is not null)
        {
            using var stream = new MemoryStream();
            txBase.Save(stream, ImageFormat.Png);
            picture = new("picture.png", "image/png", stream.ToArray());
        }
        return new SstvExchange(1, name, CaptureExchangeTemplate(), picture);
    }

    private void ImportExchange()
    {
        using var dialog = new OpenFileDialog { Filter = "SSTV exchange|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ApplyExchangeDraft(SstvExchange.Read(dialog.FileName));
    }

    private void ApplyExchangeDraft(SstvExchange draft)
    {
        if (draft.Template is { } template && !SstvTxModeProfile.All.Any(m => m.Name == template.ModeName))
            throw new InvalidDataException("Unsupported SSTV mode: " + template.ModeName);
        Bitmap? picture = null;
        if (draft.Picture is { } item)
        {
            using var stream = new MemoryStream(item.Data);
            using var decoded = new Bitmap(stream);
            picture = SstvImageLibrary.ScaleForEditing(decoded);
        }
        try
        {
            if (draft.Template is { } next) ApplyExchangeTemplate(next);
            if (picture is not null)
            {
                SetTxImage(picture);
                picture = null;
            }
            RefreshTxPreview();
            txStatus.Text = "Imported SSTV exchange; save template explicitly if desired.";
        }
        finally { picture?.Dispose(); }
    }

    private static SstvTextLayer ExchangeLayout(SstvExchangeCaption item) =>
        new(item.X / 100f, item.Y / 100f, item.Size,
            ((item.Opacity ?? 255) << 24) | Convert.ToInt32(item.Color[1..], 16));

    private void ApplyExchangeTemplate(SstvExchangeTemplate value)
    {
        modeBox.SelectedItem = SstvTxModeProfile.All.First(m => m.Name == value.ModeName);
        templateBox.SelectedItem = value.Style ?? "经典呼号";
        var layers = value.Layers;
        ApplyUserTemplate(new SstvUserTemplate("Imported SSTV", value.Style ?? "经典呼号",
            layers[2].Text, DateTime.UtcNow)
        {
            MyCallText = layers[0].Text, TheirCallText = layers[1].Text,
            MyCallStyle = ExchangeLayout(layers[0]), TheirCallStyle = ExchangeLayout(layers[1]),
            OverlayStyle = ExchangeLayout(layers[2]),
            ExtraCaptions = layers.Skip(3).Select(x => new SstvAdditionalCaption(x.Text, ExchangeLayout(x))).ToArray(),
            Graphics = value.Graphics
        });
        txIdCallInput.Text = value.Call;
        txCwId.Checked = value.Cw;
        txFskId.Checked = value.Fsk;
    }
}
