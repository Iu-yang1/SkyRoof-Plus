using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private List<SstvGraphicLayer> graphicsLayers = new();

    private void EditGraphics()
    {
        var draft = graphicsLayers.Select(x => x with { }).ToList();
        using var dialog = new Form { Text = "SSTV Graphics / 图元", Width = 720, Height = 560, StartPosition = FormStartPosition.CenterParent };
        var list = new ListBox { Dock = DockStyle.Left, Width = 180 };
        var properties = new PropertyGrid { Dock = DockStyle.Fill, HelpVisible = true };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 70, AutoScroll = true };
        var status = new Label { Dock = DockStyle.Bottom, Height = 36 };
        var apply = new Button { Text = "Apply / 应用", AutoSize = true };
        void RefreshList(int index)
        {
            list.Items.Clear();
            foreach (var item in draft) list.Items.Add(item);
            if (draft.Count > 0) list.SelectedIndex = Math.Clamp(index, 0, draft.Count - 1);
            else properties.SelectedObject = null;
        }
        void Add(SstvGraphicLayer layer)
        {
            var next = draft.Append(layer).ToArray();
            if (!SstvGraphicLayer.ValidAll(next)) { status.Text = "Invalid layer or template image budget exceeded."; return; }
            draft.Add(layer);
            RefreshList(draft.Count - 1);
        }
        void Button(string label, Action action)
        {
            var button = new Button { Text = label, AutoSize = true };
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) { status.Text = error.Message; }
            };
            actions.Controls.Add(button);
        }
        list.SelectedIndexChanged += (_, _) => properties.SelectedObject = list.SelectedItem;
        Button("Rectangle", () => Add(new()));
        Button("Ellipse", () => Add(new() { Kind = "ellipse" }));
        Button("Line", () => Add(new() { Kind = "line", Stroke = 1 }));
        Button("Import image", () =>
        {
            using var picker = new OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            using var image = SstvImageLibrary.LoadForEditing(picker.FileName, 320);
            Add(new() { Kind = "image", Png = SstvGraphicRenderer.CapturePng(image) });
        });
        Button("Use current picture", () => { if (txBase != null) Add(new() { Kind = "image", Png = SstvGraphicRenderer.CapturePng(txBase) }); });
        Button("Delete", () => { int i = list.SelectedIndex; if (i >= 0) { draft.RemoveAt(i); RefreshList(i); } });
        Button("Up", () => Move(-1));
        Button("Down", () => Move(1));
        void Move(int delta)
        {
            int i = list.SelectedIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= draft.Count) return;
            (draft[i], draft[j]) = (draft[j], draft[i]); RefreshList(j);
        }
        apply.Click += (_, _) =>
        {
            if (!SstvGraphicLayer.ValidAll(draft.ToArray())) { status.Text = "Invalid graphics: check percentages, colors, kind and image data."; return; }
            graphicsLayers = draft;
            RefreshTxPreview();
            dialog.DialogResult = DialogResult.OK;
        };
        actions.Controls.Add(apply);
        dialog.Controls.Add(properties);
        dialog.Controls.Add(list);
        dialog.Controls.Add(actions);
        dialog.Controls.Add(status);
        RefreshList(0);
        dialog.ShowDialog(this);
    }
}
