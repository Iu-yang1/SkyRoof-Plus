using SkyRoof.CW;

namespace SkyRoof
{
  public sealed partial class CwConsolePanel
  {
    private readonly Label DraftStatusLabel=new();
    private readonly Label KeySpeedReadbackLabel=new();
    private readonly Button ReadKeyerBtn=new();
    private readonly Label ShortcutLabel=new();
    private readonly CwSpeedDraft speedDraft=new();
    private bool updatingSpeedEditor,speedApplyInProgress,stopRequestInProgress,stopUnverified;
    private string? composerFeedback;

    private static string CwUi(string english,string chinese)=>
      UiLocalizationService.Current==UiLanguage.SimplifiedChinese?chinese:english;

    internal static TableLayoutPanel CreateQsoDeckLayout()
    {
      var deck=new TableLayoutPanel
      {
        Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,
        Margin=new Padding(0),Padding=new Padding(0)
      };
      deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,40));
      deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,60));
      deck.RowStyles.Add(new RowStyle(SizeType.Percent,100));
      return deck;
    }

    private Control BuildQsoDeck()
    {
      var deck=CreateQsoDeckLayout();
      SelectedRxView.AutoSize=false;
      SelectedRxView.Margin=new Padding(0,2,3,0);
      deck.Controls.Add(BuildReceiveTabs(),0,0);
      deck.Controls.Add(BuildTransmitPanel(),1,0);
      var workspace=CreateQsoWorkspaceLayout();
      workspace.Controls.Add(BuildQsoStrip(),0,0);
      workspace.Controls.Add(deck,0,1);
      return workspace;
    }

    internal static TableLayoutPanel CreateQsoWorkspaceLayout()
    {
      var workspace = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(0)
      };
      workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
      workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      return workspace;
    }

    internal static TableLayoutPanel CreateTransmitLayout()
    {
      var layout = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = new Padding(0)
      };
      layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      foreach (int height in new[] { 30, 34, 36, 32, 24 })
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
      layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      return layout;
    }

    private Control BuildTransmitPanel()
    {
      var group=new GroupBox
      {
        Dock=DockStyle.Fill,Text="CW TX",BackColor=CwConsolePalette.Card,
        ForeColor=CwConsolePalette.Text,Margin=new Padding(3,2,0,0),Padding=new Padding(7)
      };
      var layout=CreateTransmitLayout();
      TxStatusLabel.Dock=DockStyle.Fill;
      TxStatusLabel.AutoEllipsis=true;
      TxStatusLabel.TextAlign=ContentAlignment.MiddleLeft;
      layout.Controls.Add(TxStatusLabel,0,0);
      TxTextBox.Dock=DockStyle.Fill;
      TxTextBox.MaxLength=CwMessageTiming.MaxCharacters;
      TxTextBox.Font=new Font(FontFamily.GenericMonospace,11);
      TxTextBox.BackColor=CwConsolePalette.Card;
      TxTextBox.ForeColor=CwConsolePalette.Text;
      TxTextBox.TextChanged+=(_,_)=>{composerFeedback=null;RefreshTransmitUi();};
      layout.Controls.Add(TxTextBox,0,1);
      layout.Controls.Add(BuildSendActions(),0,2);
      layout.Controls.Add(BuildSpeedActions(),0,3);
      DraftStatusLabel.Dock=DockStyle.Fill;
      DraftStatusLabel.AutoEllipsis=true;
      layout.Controls.Add(DraftStatusLabel,0,4);
      layout.Controls.Add(BuildMacroGrid(),0,5);
      group.Controls.Add(layout);
      RefreshWorkspaceLabels();
      return group;
    }

    internal static TableLayoutPanel CreateSendActionsLayout()
    {
      var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
      row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      return row;
    }

    private Control BuildSendActions()
    {
      var row = CreateSendActionsLayout();
      ShortcutLabel.Dock=DockStyle.Fill;
      ShortcutLabel.AutoEllipsis=true;
      ShortcutLabel.TextAlign=ContentAlignment.MiddleLeft;
      ShortcutLabel.ForeColor=CwConsolePalette.SubtleText;
      SendTxBtn.Dock=StopTxBtn.Dock=DockStyle.Fill;
      SendTxBtn.FlatStyle=FlatStyle.Flat;
      SendTxBtn.BackColor=CwConsolePalette.Selected;
      SendTxBtn.ForeColor=CwConsolePalette.Text;
      SendTxBtn.Click+=SendTxBtn_Click;
      StopTxBtn.Text="STOP";
      StopTxBtn.BackColor=CwConsolePalette.Danger;
      StopTxBtn.ForeColor=Color.White;
      StopTxBtn.UseVisualStyleBackColor=false;
      StopTxBtn.Click+=StopTxBtn_Click;
      row.Controls.Add(ShortcutLabel,0,0);
      row.Controls.Add(SendTxBtn,1,0);
      row.Controls.Add(StopTxBtn,2,0);
      ControlToolTip.SetToolTip(StopTxBtn,"Esc — STOP / cancel preflight");
      return row;
    }

    internal static TableLayoutPanel CreateSpeedActionsLayout()
    {
      var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
      row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
      row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      return row;
    }

    private Control BuildSpeedActions()
    {
      var row = CreateSpeedActionsLayout();
      KeySpeedReadbackLabel.Dock=DockStyle.Fill;
      KeySpeedReadbackLabel.AutoEllipsis=true;
      KeySpeedReadbackLabel.TextAlign=ContentAlignment.MiddleLeft;
      KeySpeedBox.Minimum=(decimal)CwMessageTiming.MinimumWpm;
      KeySpeedBox.Maximum=(decimal)CwMessageTiming.MaximumWpm;
      KeySpeedBox.DecimalPlaces=1;
      KeySpeedBox.Increment=.5m;
      KeySpeedBox.Value=speedDraft.Value;
      KeySpeedBox.Dock=DockStyle.Fill;
      KeySpeedBox.ValueChanged+=(_,_)=>{if(!updatingSpeedEditor)speedDraft.Edit(KeySpeedBox.Value);};
      SetKeySpeedBtn.Dock=ReadKeyerBtn.Dock=DockStyle.Fill;
      SetKeySpeedBtn.Click+=SetKeySpeedBtn_Click;
      ReadKeyerBtn.Click+=async (_,_)=>await ReadKeyerStatusAsync();
      row.Controls.Add(KeySpeedReadbackLabel,0,0);
      row.Controls.Add(KeySpeedBox,1,0);
      row.Controls.Add(SetKeySpeedBtn,2,0);
      row.Controls.Add(ReadKeyerBtn,3,0);
      return row;
    }

    internal static TableLayoutPanel CreateMacroGrid()
    {
      var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=2,Margin=new Padding(0)};
      for(int i=0;i<4;i++)grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
      for(int i=0;i<2;i++)grid.RowStyles.Add(new RowStyle(SizeType.Percent,50));
      return grid;
    }

    private Control BuildMacroGrid()
    {
      var grid=CreateMacroGrid();
      for(int i=0;i<MacroButtons.Length;i++)
      {
        int index=i;
        Button button=MacroButtons[i];
        button.Dock=DockStyle.Fill;
        button.Margin=new Padding(2);
        button.AutoEllipsis=true;
        button.FlatStyle=FlatStyle.Flat;
        button.FlatAppearance.BorderColor=CwConsolePalette.Border;
        button.BackColor=CwConsolePalette.Surface;
        button.ForeColor=CwConsolePalette.Text;
        button.Click+=async (_,_)=>{
          if((ModifierKeys&Keys.Shift)!=0)await SendMacroAsync(index);
          else LoadMacroIntoComposer(index);
        };
        button.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Right)EditMacro(index);};
        grid.Controls.Add(button,i%4,i/4);
      }
      return grid;
    }

    private void RefreshWorkspaceLabels()
    {
      SendTxBtn.Text=UiLocalizationService.Get("Cw.Send");
      SetKeySpeedBtn.Text=CwUi("Set WPM","设速度");
      ReadKeyerBtn.Text=CwUi("Read","回读");
      ShortcutLabel.Text=CwUi("Ctrl+Enter · Send","Ctrl+Enter · 发送");
      ControlToolTip.SetToolTip(ShortcutLabel,"F1–F8 load · Shift+F1–F8 send · Esc STOP");
    }

    private void SyncSpeedEditor()
    {
      if(KeySpeedBox.ContainsFocus||KeySpeedBox.Value==speedDraft.Value)return;
      updatingSpeedEditor=true;
      try{KeySpeedBox.Value=Math.Clamp(speedDraft.Value,KeySpeedBox.Minimum,KeySpeedBox.Maximum);}
      finally{updatingSpeedEditor=false;}
    }

    private async Task ReadKeyerStatusAsync()
    {
      if(ctx.CwTransmit is not { } tx||statusPollInProgress||sendRequestInProgress||stopRequestInProgress||tx.State.Sending)return;
      statusPollInProgress=true;
      RefreshTransmitUi();
      await PollTransmitStatusAsync(tx);
    }

    private void RefreshTransmitUi()
    {
      CwTransmitController? tx=ctx.CwTransmit;
      CwTransmitState state=tx?.State??default;
      bool busy=state.Sending||sendRequestInProgress||stopRequestInProgress;
      var preview=CwComposerPreview.Evaluate(TxTextBox.Text,state.RadioStatus?.Wpm);
      SendTxBtn.Enabled=tx!=null&&!busy&&preview.CanSend;
      StopTxBtn.Enabled=tx!=null&&!stopRequestInProgress&&(state.Sending||sendRequestInProgress);
      ReadKeyerBtn.Enabled=SetKeySpeedBtn.Enabled=tx!=null&&!busy&&!statusPollInProgress;
      KeySpeedBox.Enabled=tx!=null&&!busy&&!speedApplyInProgress;
      TxTextBox.ReadOnly=false; // draft is never the controller's immutable active text
       if(state.RadioStatus is CwKeyerStatus radio)speedDraft.Observe(radio.Wpm);
      SyncSpeedEditor();
      RefreshComposerLabels(preview,state);
      RefreshTxStatus(tx,state);
      RefreshQsoActions(busy);
      RefreshActivity();
    }

    private void RefreshComposerLabels(CwComposerPreview preview,CwTransmitState state)
    {
      string speed=speedDraft.Actual is double actual?$"{actual:F1} WPM":CwUi("WPM —","速度 —");
      SetStatusLabel(KeySpeedReadbackLabel,speed+(speedDraft.Dirty?CwUi(" · edit"," · 待应用"):""));
      SetStatusTip(KeySpeedReadbackLabel,state.RadioStatus is CwKeyerStatus radio
        ?$"{radio.Mode} · BK-IN {radio.BreakIn} · {radio.ActualTxFrequencyHz:N0} Hz":CwUi("Read radio status","读取电台状态"));
      string length=CwUi("Draft","草稿")+$" {TxTextBox.TextLength}/{CwMessageTiming.MaxCharacters}";
      string duration=preview.Seconds is double seconds?$" · ~{seconds:F1}s":"";
      string error=composerFeedback??preview.Error??"";
      SetStatusLabel(DraftStatusLabel,length+duration+(error.Length>0?" · "+error:""));
      DraftStatusLabel.ForeColor=error.Length>0?CwConsolePalette.Warning:CwConsolePalette.SubtleText;
      SetStatusTip(DraftStatusLabel,DraftStatusLabel.Text);
    }

    private void RefreshTxStatus(CwTransmitController? tx,CwTransmitState state)
    {
      string phase=tx==null?UiLocalizationService.Get("Cw.TxUnavailable"):
        stopUnverified?CwUi("STOP NOT VERIFIED — check radio","STOP 未确认 — 检查电台"):
        stopRequestInProgress?CwUi("STOP requested","正在停止"):
        state.Sending?UiLocalizationService.Get("Cw.TxSending"):
        sendRequestInProgress?UiLocalizationService.Get("Cw.TxPreflight"):
        state.Armed?UiLocalizationService.Get("Cw.TxReady"):UiLocalizationService.Get("Cw.TxIdle");
      string detail=state.Sending?$" · {state.ActiveText}":"";
      if(state.Sending&&state.WatchdogDueUtc is DateTime due)
        detail+=$" · STOP ≤{Math.Max(0,(due-DateTime.UtcNow).TotalSeconds):F1}s";
      if(state.RadioStatus is CwKeyerStatus radio&&tx!=null)
        detail+=$" · {radio.Mode} · {radio.Wpm:F1} WPM"+FormatTxFrequencyGuard(tx,radio);
      if(!string.IsNullOrWhiteSpace(state.LastError))detail+=" · "+state.LastError;
      SetStatusLabel(HeaderTxStatusLabel,phase);
      SetStatusLabel(TxStatusLabel,phase+detail);
      TxStatusLabel.ForeColor=HeaderTxStatusLabel.ForeColor=state.Sending||stopUnverified
        ?CwConsolePalette.Danger:CwConsolePalette.Text;
      SetStatusTip(TxStatusLabel,TxStatusLabel.Text);
    }

    private static void SetStatusLabel(Label label,string text)
    {
      if(label.Text!=text)label.Text=text;
    }

    private void SetStatusTip(Control control,string text)
    {
      if(ControlToolTip.GetToolTip(control)!=text)ControlToolTip.SetToolTip(control,text);
    }
  }
}
