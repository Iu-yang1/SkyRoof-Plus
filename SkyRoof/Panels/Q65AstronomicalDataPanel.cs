using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed class Q65AstronomicalDataPanel : DockContent
{
    private readonly Label data = new() { Dock = DockStyle.Fill, Padding = new Padding(8) };
    public Q65AstronomicalDataPanel(Context ctx)
    {
        Name = nameof(Q65AstronomicalDataPanel);
        Width = 340; Height = 480;
        AutoScaleMode = AutoScaleMode.Dpi;
        Controls.Add(data);
        UiLocalizationService.Bind(this, () =>
        {
            Text = TabText = UiLocalizationService.Get("Q65.Astronomy");
            if (ctx.Q65ConsolePanel == null) data.Text = UiLocalizationService.Get("Q65.Stopped");
        });
        if (ctx.Q65ConsolePanel != null) SetData(ctx.Q65ConsolePanel.AstronomyText);
        ctx.Q65AstronomicalDataPanel = this;
        FormClosed += (_, _) => { if (ReferenceEquals(ctx.Q65AstronomicalDataPanel, this)) ctx.Q65AstronomicalDataPanel = null; };
    }
    internal void SetData(string text) => data.Text = text;
}
