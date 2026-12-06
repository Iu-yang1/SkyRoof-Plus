using System.Text.RegularExpressions;

namespace SkyRoof.CW
{
  public readonly record struct CwQsoFields(string Call,string MyCall,string Sent,string Received)
  {
    public static bool ValidCall(string value)
      =>value.Length is >=3 and <=15&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='/')&&
        value.Any(char.IsAsciiDigit)&&value.Any(char.IsAsciiLetter)&&
        value[0]!='/'&&value[^1]!='/'&&!value.Contains("//");

    public static string NormalizeRst(string value)=>value.Trim().ToUpperInvariant().Replace('N','9');
    public static bool ValidRst(string value)
    {
      string rst=NormalizeRst(value);
      return rst.Length==3&&rst[0] is >= '1' and <= '5'&&
        rst[1] is >= '1' and <= '9'&&rst[2] is >= '1' and <= '9';
    }

    internal string Resolve(string token)
    {
      string value=token switch
      {
        "CALL"=>Call,"MYCALL"=>MyCall,"RST"=>Sent,"RST_SENT"=>Sent,"RST_RCVD"=>Received,
        _=>throw new ArgumentException("Unknown CW macro variable: "+token)
      };
      value=(value??"").Trim().ToUpperInvariant();
      if(token is "CALL" or "MYCALL"? !ValidCall(value):!ValidRst(value))
        throw new ArgumentException("Set a valid "+token+" before loading this macro.");
      return value;
    }
  }

  public static partial class CwMacroTemplate
  {
    public const int MaxTemplateCharacters=128;
    [GeneratedRegex(@"\{([A-Z_]+)\}",RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    public static void Validate(string template)
    {
      if(template.Length>MaxTemplateCharacters)throw new ArgumentException("CW macro template exceeds 128 characters.");
      string sample=Tokens().Replace(template.ToUpperInvariant(),m=>m.Groups[1].Value switch
      {
        "CALL" or "MYCALL"=>"A",
        "RST" or "RST_SENT" or "RST_RCVD"=>"599",
        _=>throw new ArgumentException("Unknown CW macro variable: "+m.Value)
      });
      CwMessageTiming.ValidateText(sample);
    }

    public static string Expand(string template,CwQsoFields fields)
    {
      Validate(template);
      string text=Tokens().Replace(template.Trim().ToUpperInvariant(),m=>fields.Resolve(m.Groups[1].Value));
      CwMessageTiming.ValidateText(text);
      return text;
    }
  }

  internal enum CwQsoStep { Cq, Call, Report, Confirm, Review }
  internal static class CwQsoWorkflow
  {
    internal static string Template(CwQsoStep step)=>step switch
    {
      CwQsoStep.Cq=>"CQ CQ DE {MYCALL} K",
      CwQsoStep.Call=>"{CALL} DE {MYCALL} K",
      CwQsoStep.Report=>"{CALL} {RST} {RST} K",
      CwQsoStep.Confirm=>"{CALL} R TU 73",
      _=>throw new InvalidOperationException("Review the QSO rather than sending a message.")
    };

    internal static CwQsoStep AfterAccepted(CwQsoStep step)=>step switch
    {
      CwQsoStep.Call=>CwQsoStep.Report,
      CwQsoStep.Report=>CwQsoStep.Confirm,
      CwQsoStep.Confirm=>CwQsoStep.Review,
      _=>step
    };
  }

  internal static class CwTuneGeometry
  {
    // Native SDR CW: complex signed baseband plus the Slicer's +600Hz
    // mixer. Restrict to its configured 500Hz channel, not arbitrary AF.
    internal static bool TryDelta(double af,DateTime sample,
      (DateTime Utc,double ModelRf) anchor,double replayedModel,out double delta)
    {
      delta=0;
      if(!double.IsFinite(af)||af is <350 or >850||anchor.Utc>sample||
         (sample-anchor.Utc).TotalSeconds>1||!double.IsFinite(anchor.ModelRf)||
         !double.IsFinite(replayedModel)||Math.Abs(replayedModel-anchor.ModelRf)>.5)return false;
      delta=af-600;
      return true;
    }

    // Convert a signed beat observation into a correction relative to the
    // model at the same epoch. This transfers the existing AFC residual into
    // RIT exactly once; the new manual reference replaces the old servo.
    internal static bool TryRfDelta(double af,double pitch,int side,double receiverRf,double modelRf,out double delta)
    {
      delta=0;
      if(!double.IsFinite(af)||af<=0||!double.IsFinite(pitch)||pitch<=0||side is not (1 or -1)||
         !double.IsFinite(receiverRf)||receiverRf<=0||!double.IsFinite(modelRf)||modelRf<=0)return false;
      delta=receiverRf-modelRf+side*(af-pitch);
      return double.IsFinite(delta);
    }

    internal static int CwSide(byte mode,int normalSide)=>normalSide is 1 or -1
      ? mode switch {3=>normalSide,7=>-normalSide,_=>0}:0;
  }

  // RF center is recorded from the applied mixer, not from the UI target.
  // A sample outside the retained block intervals has no coordinate.
  internal sealed class CwRfTimeline
  {
    private readonly object gate=new();
    private readonly Queue<(DateTime Start,DateTime End,double First,double Last)> blocks=new();
    private DateTime lastEnd;
    internal void Record(DateTime start,DateTime end,double first,double last)
    {
      lock(gate)
      {
        if(!double.IsFinite(first)||!double.IsFinite(last)||start>=end)
        {blocks.Clear();lastEnd=default;return;}
        if(end<lastEnd)blocks.Clear();
        lastEnd=end;
        blocks.Enqueue((start,end,first,last));
        while(blocks.Count>1024||end-blocks.Peek().End>TimeSpan.FromSeconds(12))blocks.Dequeue();
      }
    }
    internal bool TryGet(DateTime sample,out double rf)
    {
      lock(gate)
      {
        foreach(var block in blocks.Reverse())
          if(sample>=block.Start&&sample<=block.End)
          {
            rf=block.First+(block.Last-block.First)*(sample-block.Start).TotalSeconds/(block.End-block.Start).TotalSeconds;
            return true;
          }
      }
      rf=double.NaN;return false;
    }
  }

  internal readonly record struct CwActivity(DateTime Utc,string Kind,string Text);
  internal sealed class CwActivityLog
  {
    private readonly Queue<CwActivity> entries=new();
    private readonly Dictionary<string,string> lastRx=new();
    internal int Version {get;private set;}
    internal IReadOnlyList<CwActivity> Entries=>entries.ToArray();
    internal void Add(DateTime utc,string kind,string text)
    {
      if(string.IsNullOrWhiteSpace(text))return;
      entries.Enqueue(new(utc,kind,text));
      if(entries.Count>200)entries.Dequeue();
      Version++;
    }

    internal void ObserveRx(string key,string committed,DateTime utc)
    {
      string previous=lastRx.GetValueOrDefault(key,"");
      if(committed==previous)return;
      string delta=committed.StartsWith(previous,StringComparison.Ordinal)?committed[previous.Length..]:committed;
      if(lastRx.Count>=64&&!lastRx.ContainsKey(key))lastRx.Remove(lastRx.Keys.First());
      lastRx[key]=committed;
      Add(utc,"RX",delta);
    }
  }
}
