using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed class Q65WideGraphPanel : DockContent
{
    private readonly Context ctx;
    private readonly Q65Waterfall graph = new() { Dock = DockStyle.Fill };
    public Q65WideGraphPanel(Context ctx)
    {
        this.ctx = ctx;
        Name = nameof(Q65WideGraphPanel);
        Width = 1060; Height = 320;
        AutoScaleMode = AutoScaleMode.Dpi;
        Controls.Add(graph);
        graph.MouseDoubleClick += (_, e) =>
            ctx.Q65ConsolePanel?.SetGraphFrequency(e.X * 4000 / Math.Max(1, graph.Width), ModifierKeys);
        UiLocalizationService.Bind(this, () => Text = TabText = UiLocalizationService.Get("Q65.WideGraph"));
        ctx.Q65WideGraphPanel = this;
        FormClosed += (_, _) => { if (ReferenceEquals(ctx.Q65WideGraphPanel, this)) ctx.Q65WideGraphPanel = null; };
    }
    internal void Push(float[] levels) => graph.Push(levels);
}
