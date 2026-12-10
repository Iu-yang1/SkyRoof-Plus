namespace SkyRoof;

public partial class MainForm
{
    private readonly ToolStripMenuItem Q65ConsoleMNU = new();
    private readonly ToolStripMenuItem Q65WideGraphMNU = new();
    private readonly ToolStripMenuItem Q65AstronomicalDataMNU = new();

    private void ConfigureQ65ConsoleMenuItem()
    {
        Q65ConsoleMNU.Name = "Q65ConsoleMNU";
        Q65ConsoleMNU.Click += (_, _) =>
        {
            if (ctx.Q65ConsolePanel == null) ShowFloatingPanel(new Q65ConsolePanel(ctx));
            else ctx.Q65ConsolePanel.Close();
        };
        Q65WideGraphMNU.Click += (_, _) =>
        {
            if (ctx.Q65WideGraphPanel == null) ShowFloatingPanel(new Q65WideGraphPanel(ctx));
            else ctx.Q65WideGraphPanel.Close();
        };
        Q65AstronomicalDataMNU.Click += (_, _) =>
        {
            if (ctx.Q65AstronomicalDataPanel == null) ShowFloatingPanel(new Q65AstronomicalDataPanel(ctx));
            else ctx.Q65AstronomicalDataPanel.Close();
        };
        int index = GroupViewPanelMNU.DropDownItems.IndexOf(Ft4ConsoleMNU);
        int position = index < 0 ? GroupViewPanelMNU.DropDownItems.Count : index + 1;
        GroupViewPanelMNU.DropDownItems.Insert(position++, Q65ConsoleMNU);
        GroupViewPanelMNU.DropDownItems.Insert(position++, Q65WideGraphMNU);
        GroupViewPanelMNU.DropDownItems.Insert(position, Q65AstronomicalDataMNU);
        UiLocalizationService.Bind(this, () =>
        {
            Q65ConsoleMNU.Text = UiLocalizationService.Get("Q65.Title");
            Q65WideGraphMNU.Text = UiLocalizationService.Get("Q65.WideGraph");
            Q65AstronomicalDataMNU.Text = UiLocalizationService.Get("Q65.Astronomy");
        });
    }
}
