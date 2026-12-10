using SkyRoof.CW;

namespace SkyRoof
{
  public sealed partial class CwConsolePanel
  {
    private readonly TextBox QsoCallBox=new(){MaxLength=15,CharacterCasing=CharacterCasing.Upper};
    private readonly TextBox SentRstBox=new(){MaxLength=3,Text="599",CharacterCasing=CharacterCasing.Upper};
    private readonly TextBox ReceivedRstBox=new(){MaxLength=3,CharacterCasing=CharacterCasing.Upper};
    private readonly ComboBox QsoStepBox=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly Button PrepareQsoBtn=new(),ReviewQsoBtn=new(),TuneRxBtn=new(),NewQsoBtn=new();
    private readonly RichTextBox ActivityView=new(){Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false,
      WordWrap=true,BackColor=CwConsolePalette.Card,ForeColor=CwConsolePalette.Text};
    private readonly CwActivityLog activity=new();
    private int activityVersion=-1;
    private QsoRadioContext? qsoRadio;
    private (DateTime Utc,double ModelRf) previousTuneAnchor,tuneAnchor;
    private string? preparedText;
    private CwQsoFields preparedFields;
    private CwQsoStep preparedStep;
    private long qsoIdentityRevision;
    private readonly Queue<IcomScopeHardwareFilter> cwFilters=new();

    private CwQsoFields ReadQsoFields()=>new(QsoCallBox.Text.Trim(),ctx.Settings.User.Call??"",
      SentRstBox.Text.Trim(),ReceivedRstBox.Text.Trim());
    private CwQsoStep CurrentQsoStep=>QsoStepBox.SelectedItem is CwQsoStep step?step:CwQsoStep.Call;

    internal static TableLayoutPanel CreateQsoStripLayout()
    {
      var strip = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 2, Margin = new Padding(0) };
      foreach (int width in new[] { 0, 60, 60, 110, 88, 94, 82 })
        strip.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, width));
      strip.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
      strip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      return strip;
    }

    private Control BuildQsoStrip()
    {
      var strip = CreateQsoStripLayout();
      AddQsoField(strip,0,"CALL",QsoCallBox);
      AddQsoField(strip,1,"RST TX",SentRstBox);
      AddQsoField(strip,2,"RST RX",ReceivedRstBox);
      QsoStepBox.DataSource=Enum.GetValues<CwQsoStep>();
      QsoStepBox.SelectedItem=CwQsoStep.Call;
      AddQsoField(strip,3,"QSO STEP",QsoStepBox);
      AddQsoAction(strip,4,PrepareQsoBtn,PrepareQso);
      AddQsoAction(strip,5,ReviewQsoBtn,ReviewQso);
      AddQsoAction(strip,6,NewQsoBtn,NewQso);
      QsoCallBox.TextChanged+=(_,_)=>{qsoRadio=null;preparedText=null;qsoIdentityRevision++;};
      RefreshQsoLabels();
      return strip;
    }

    private static void AddQsoField(TableLayoutPanel strip,int column,string label,Control editor)
    {
      strip.Controls.Add(new Label{Text=label,Dock=DockStyle.Fill,ForeColor=CwConsolePalette.SubtleText},column,0);
      editor.Dock=DockStyle.Fill;
      strip.Controls.Add(editor,column,1);
    }

    private static void AddQsoAction(TableLayoutPanel strip,int column,Button button,Action action)
    {
      button.Dock=DockStyle.Fill;
      button.Click+=(_,_)=>action();
      strip.Controls.Add(button,column,1);
    }

    private Control BuildReceiveTabs()
    {
      var tabs=new TabControl{Dock=DockStyle.Fill};
      var rx=new TabPage("RX");
      var history=new TabPage("Timeline");
      var tools=new Panel{Dock=DockStyle.Bottom,Height=28};
      TuneRxBtn.Dock=DockStyle.Right;TuneRxBtn.Width=100;
      TuneRxBtn.Click+=(_,_)=>TuneSelectedRx();
      tools.Controls.Add(TuneRxBtn);
      rx.Controls.Add(SelectedRxView);
      rx.Controls.Add(tools);
      history.Controls.Add(ActivityView);
      tabs.TabPages.Add(rx);tabs.TabPages.Add(history);
      return tabs;
    }

    private void RefreshQsoLabels()
    {
      PrepareQsoBtn.Text=CwUi("Prepare","准备");
      ReviewQsoBtn.Text=CwUi("Log…","日志…");
      NewQsoBtn.Text=CwUi("New QSO","新通联");
      TuneRxBtn.Text=CwUi("Tune RX","接收调谐");
      ControlToolTip.SetToolTip(PrepareQsoBtn,"Prepare the selected QSO step; never sends automatically.");
      ControlToolTip.SetToolTip(ReviewQsoBtn,"Open the existing QSO entry for review and explicit logging.");
    }

    private void RefreshQsoActions(bool busy)
    {
      PrepareQsoBtn.Enabled=true;
      ReviewQsoBtn.Enabled=!busy&&CwQsoFields.ValidCall(QsoCallBox.Text.Trim());
      NewQsoBtn.Enabled=!busy;
    }

    private void PrepareQso()
    {
      if(CurrentQsoStep==CwQsoStep.Review)
      {
        if(ReviewQsoBtn.Enabled)ReviewQso();
        return;
      }
      try
      {
        var fields=ReadQsoFields();
        string text=CwMacroTemplate.Expand(CwQsoWorkflow.Template(CurrentQsoStep),fields);
        TxTextBox.Text=text;
        preparedText=text;preparedFields=fields;preparedStep=CurrentQsoStep;
        TxTextBox.Focus();TxTextBox.SelectionStart=TxTextBox.TextLength;
      }
      catch(ArgumentException ex){composerFeedback=ex.Message;RefreshTransmitUi();}
    }

    private readonly record struct QsoRadioContext(DateTime Utc,string Band,string Satellite);
    private readonly record struct QsoIntent(CwQsoFields Fields,CwQsoStep? Step,QsoRadioContext Radio,long Revision);
    private QsoRadioContext CaptureQsoRadio()
    {
      var owner=ctx.FrequencyControl;
      bool terrestrial=owner.RadioLink.IsTerrestrial;
      return new(DateTime.UtcNow,owner.GetBandName(!terrestrial),
        terrestrial?"":ctx.SatelliteSelector.SelectedSatellite?.LotwName??"");
    }
    private QsoIntent CaptureQsoIntent(string text)
    {
      var fields=ReadQsoFields();
      CwQsoStep? step=text==preparedText&&fields==preparedFields&&CurrentQsoStep==preparedStep?preparedStep:null;
      return new(fields,step,CaptureQsoRadio(),qsoIdentityRevision);
    }

    private void RecordAcceptedQsoSend(QsoIntent intent,string text)
    {
      activity.Add(DateTime.UtcNow,"TX accepted",text);
      if(ReadQsoFields()!=intent.Fields||intent.Revision!=qsoIdentityRevision)return;
      if(CwQsoFields.ValidCall(intent.Fields.Call))qsoRadio??=intent.Radio;
      if(intent.Step is CwQsoStep step&&CurrentQsoStep==step&&preparedText==text)
      {
        QsoStepBox.SelectedItem=CwQsoWorkflow.AfterAccepted(step);
        preparedText=null;
      }
    }

    private void NewQso()
    {
      qsoIdentityRevision++;
      QsoCallBox.Clear();ReceivedRstBox.Clear();SentRstBox.Text="599";
      QsoStepBox.SelectedItem=CwQsoStep.Call;
      preparedText=null;qsoRadio=null;
      TxTextBox.Clear();QsoCallBox.Focus();
    }

    private void ReviewQso()
    {
      var fields=ReadQsoFields();
      if(!CwQsoFields.ValidCall(fields.Call)){composerFeedback="Enter the QSO callsign.";RefreshTransmitUi();return;}
      if(fields.Sent.Length>0&&!CwQsoFields.ValidRst(fields.Sent)||
         fields.Received.Length>0&&!CwQsoFields.ValidRst(fields.Received))
      {composerFeedback="Check RST (599 or 5NN); leave unknown reports blank.";RefreshTransmitUi();return;}
      var radio=qsoRadio??CaptureQsoRadio();
      if(ctx.QsoEntryPanel is {IsDisposed:false}&&MessageBox.Show(this,
          "Replace the draft in the existing QSO entry? It will not be logged yet.",
          "CW QSO review",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
      var info=new QsoInfo
      {
        Utc=radio.Utc,Call=fields.Call,Mode="CW",Band=radio.Band,Sat=radio.Satellite,
        Sent=CwQsoFields.NormalizeRst(fields.Sent),Recv=CwQsoFields.NormalizeRst(fields.Received),
        StationCallsign=fields.MyCall,MyGridSquare=ctx.Settings.User.Square
      };
      var entry=ctx.QsoEntryPanel;
      if(entry==null||entry.IsDisposed)
      {
        entry=new QsoEntryPanel(ctx);
        ctx.Presentation.ShowFloatingPanel(entry);
      }
      entry.SetQsoInfo(info);
      entry.Activate();
      activity.Add(DateTime.UtcNow,"QSO review",fields.Call);
    }

    private CwConsoleSlotDisplay? tuneSelection;
    private long tuneGeneration=-1;
    private void RefreshQsoReceive(CwConsoleSlotDisplay? chosen,long generation)
    {
      if(tuneGeneration!=generation)
      {
        previousTuneAnchor=tuneAnchor=default;
        tuneGeneration=generation;
        cwFilters.Clear();
      }
      tuneSelection=chosen;
      UpdateTuneAnchor(chosen);
      TuneRxBtn.Enabled=chosen is {Slot.Present:true,Slot.Track:not null};
      if(chosen is not {Slot.Present:true,Slot.Identity:not null} current)return;
      string key=$"{generation}:{current.Slot.Identity}";
      activity.ObserveRx(key,slotTextMemory.ConfirmedText(current.Slot.Index),DateTime.UtcNow);
    }

    private void UpdateTuneAnchor(CwConsoleSlotDisplay? chosen)
    {
      DateTime now=DateTime.UtcNow;
      if(ctx.Settings.CwConsole.AudioSource!=CwReceiveAudioSource.SDR&&
         ctx.CatControl.Rx?.RequestCwReceiveFilter() is { } filter&&
         (cwFilters.Count==0||cwFilters.Last().CapturedUtc!=filter.CapturedUtc))
      {
        cwFilters.Enqueue(filter);
        while(cwFilters.Count>16)cwFilters.Dequeue();
      }
      if(chosen is {Slot.Track:CwSignalTrack observed}&&previousTuneAnchor.Utc<=observed.LastSeenUtc)
        tuneAnchor=previousTuneAnchor;
      previousTuneAnchor=(now,ctx.FrequencyControl.GetAfcModelRfAt(now));
    }

    private void TuneSelectedRx()
    {
      if(ctx.CwReceiveWorker?.GetStatus().TimelineGeneration!=tuneGeneration||
         tuneSelection is not {Slot.Present:true,Slot.Track:CwSignalTrack track}||
         !track.Active||!track.Confirmed||track.Ambiguous||tuneAnchor.Utc==default||
         (track.LastSeenUtc-tuneAnchor.Utc).TotalSeconds is <0 or >1||
         (DateTime.UtcNow-track.LastSeenUtc).TotalSeconds is <0 or >1)
      {composerFeedback="Select a fresh confirmed CW carrier.";RefreshTransmitUi();return;}
      string detail;
      bool ok;
      if(ctx.Settings.CwConsole.AudioSource==CwReceiveAudioSource.SDR)
        ok=ctx.FrequencyControl.TryTuneCwSdr(track.FrequencyHz,track.LastSeenUtc,tuneAnchor,out detail);
      else
      {
        double delay=ctx.Settings.CwConsole.ExternalAfDelayMs;
        var filter=double.IsFinite(delay)&&delay is >=0 and <=10000
          ?cwFilters.LastOrDefault(f=>f.CapturedUtc<=track.LastSeenUtc.AddMilliseconds(-delay)):null;
        ok=ctx.FrequencyControl.TryTuneCwExternal(track.FrequencyHz,track.LastSeenUtc,tuneAnchor,filter,out detail);
      }
      composerFeedback=detail;
      if(ok)
      {
        activity.Add(DateTime.UtcNow,"RX tune",detail);
        previousTuneAnchor=tuneAnchor=default;
      }
      RefreshTransmitUi();
    }

    private void RefreshActivity()
    {
      if(activityVersion==activity.Version)return;
      activityVersion=activity.Version;
      ActivityView.Text=string.Join(Environment.NewLine,activity.Entries.Select(e=>$"{e.Utc:HH:mm:ss}Z  {e.Kind}  {e.Text}"));
      ActivityView.Select(ActivityView.TextLength,0);
      ActivityView.ScrollToCaret();
    }
  }
}
