using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class CwConsoleBottomLayoutTests
{
  [Theory]
  [InlineData(1180, 820, 100)]
  [InlineData(720, 560, 100)]
  [InlineData(900, 650, 125)]
  [InlineData(480, 320, 150)]
  [InlineData(1280, 720, 200)]
  public void BottomDeckRetainsEveryControlAtCompactAndScaledViewports(int width, int height, int percent)
  {
    RunSta(() =>
    {
      var root = CwConsolePanel.CreateSkimmerRootLayout();
      var controls = Populate(root);
      using var host = CwConsolePanel.CreateSkimmerScrollHost(root);
      host.Size = new Size(width, height);
      host.CreateControl();
      LayoutTree(host);
      var applyMetrics = CwConsolePanel.CaptureWorkspaceScale(root);
      using var scaler = new UniformControlScale(host, scaleRootBounds: false, maxScale: 2f);
      float factor = percent / 100f;
      scaler.Apply(factor);
      applyMetrics(factor);
      LayoutTree(host);

      Assert.True(host.AutoScroll);
      Assert.True(root.Width >= root.MinimumSize.Width);
      Assert.True(root.Height >= root.MinimumSize.Height);
      Assert.Equal(root.MinimumSize, host.AutoScrollMinSize);
      Assert.Equal(UniformControlScale.Pixel(350, factor), root.GetRowHeights()[3]);
      Assert.True(root.GetRowHeights()[2] >= UniformControlScale.Pixel(100, factor));
      foreach (var button in controls)
      {
        Assert.True(button.Height >= UniformControlScale.Pixel(24, factor),
          $"{button.Text} height={button.Height} at {percent}%");
        Assert.True(button.Width >= UniformControlScale.Pixel(52, factor),
          $"{button.Text} width={button.Width} at {percent}%");
        Assert.True(button.Parent is { } parent && parent.ClientRectangle.Contains(button.Bounds),
          $"{button.Text} clipped at {percent}%");
      }

      scaler.Apply(1f);
      applyMetrics(1f);
      host.Size = new Size(1180, 820);
      LayoutTree(host);
      Assert.Equal(350, root.GetRowHeights()[3]);
      Assert.Equal(new Size(700, 590), host.AutoScrollMinSize);
    });
  }

  private static List<Button> Populate(TableLayoutPanel root)
  {
    root.Controls.Add(new Panel { Dock = DockStyle.Fill, Height = 36 }, 0, 0);
    root.Controls.Add(new Panel { Dock = DockStyle.Fill, Height = 27 }, 0, 1);
    root.Controls.Add(new Panel { Dock = DockStyle.Fill }, 0, 2);
    var workspace = CwConsolePanel.CreateQsoWorkspaceLayout();
    var strip = CwConsolePanel.CreateQsoStripLayout();
    string[] fields = ["CALL", "RST TX", "RST RX", "QSO STEP"];
    foreach (var (field, column) in fields.Select((field, column) => (field, column)))
    {
      strip.Controls.Add(new Label { Dock = DockStyle.Fill, Text = field }, column, 0);
      strip.Controls.Add(new TextBox { Dock = DockStyle.Fill }, column, 1);
    }
    var buttons = new List<Button>();
    foreach (var (text, column) in new[] { ("Prepare", 4), ("Log…", 5), ("New QSO", 6) })
      AddButton(strip, buttons, text, column, 1);
    workspace.Controls.Add(strip, 0, 0);

    var deck = CwConsolePanel.CreateQsoDeckLayout();
    deck.Controls.Add(new CwSelectedLaneView { AutoSize = false }, 0, 0);
    var group = new GroupBox
    {
      Dock = DockStyle.Fill, Text = "CW TX", Margin = new Padding(3, 2, 0, 0),
      Padding = new Padding(7)
    };
    var tx = CwConsolePanel.CreateTransmitLayout();
    tx.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "CW TX · IDLE" }, 0, 0);
    tx.Controls.Add(new TextBox { Dock = DockStyle.Fill }, 0, 1);
    var send = CwConsolePanel.CreateSendActionsLayout();
    send.Controls.Add(new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Text = "Ctrl+Enter · Send" }, 0, 0);
    AddButton(send, buttons, "Send", 1, 0);
    AddButton(send, buttons, "STOP", 2, 0);
    tx.Controls.Add(send, 0, 2);
    var speed = CwConsolePanel.CreateSpeedActionsLayout();
    speed.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "20 WPM" }, 0, 0);
    speed.Controls.Add(new NumericUpDown { Dock = DockStyle.Fill }, 1, 0);
    AddButton(speed, buttons, "Set WPM", 2, 0);
    AddButton(speed, buttons, "Read", 3, 0);
    tx.Controls.Add(speed, 0, 3);
    tx.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Draft 0/30" }, 0, 4);
    var macros = CwConsolePanel.CreateMacroGrid();
    foreach (int index in Enumerable.Range(0, 8))
      AddButton(macros, buttons, $"F{index + 1} CQ CQ DE BG5JSU", index % 4, index / 4);
    tx.Controls.Add(macros, 0, 5);
    group.Controls.Add(tx);
    deck.Controls.Add(group, 1, 0);
    workspace.Controls.Add(deck, 0, 1);
    root.Controls.Add(workspace, 0, 3);
    return buttons;
  }

  private static void AddButton(TableLayoutPanel layout, List<Button> buttons, string text, int column, int row)
  {
    var button = new Button { Dock = DockStyle.Fill, Text = text, AutoEllipsis = true };
    layout.Controls.Add(button, column, row);
    buttons.Add(button);
  }

  private static void LayoutTree(Control control)
  {
    control.PerformLayout();
    foreach (Control child in control.Controls) LayoutTree(child);
  }

  private static void RunSta(Action action)
  {
    Exception? failure = null;
    var worker = new Thread(() =>
    {
      try { action(); }
      catch (Exception error) { failure = error; }
    });
    worker.SetApartmentState(ApartmentState.STA);
    worker.Start();
    Assert.True(worker.Join(TimeSpan.FromSeconds(20)));
    if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
  }
}
