namespace SkyRoof;

public partial class MainForm
{
    private readonly ToolStripMenuItem Q65ConsoleMNU = new("Q65 RX / TX");

    private void ConfigureQ65ConsoleMenuItem()
    {
        Q65ConsoleMNU.Name = "Q65ConsoleMNU";
        Q65ConsoleMNU.Click += (_, _) =>
        {
            if (ctx.Q65ConsolePanel == null) ShowFloatingPanel(new Q65ConsolePanel(ctx));
            else ctx.Q65ConsolePanel.Close();
        };
        int index = GroupViewPanelMNU.DropDownItems.IndexOf(Ft4ConsoleMNU);
        GroupViewPanelMNU.DropDownItems.Insert(index < 0 ? GroupViewPanelMNU.DropDownItems.Count : index + 1,
            Q65ConsoleMNU);
    }
}
