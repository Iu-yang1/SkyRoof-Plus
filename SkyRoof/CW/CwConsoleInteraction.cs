namespace SkyRoof.CW
{
  internal readonly record struct CwComposerPreview(bool CanSend,string? Error,double? Seconds)
  {
    internal static CwComposerPreview Evaluate(string text,double? actualWpm)
    {
      if(string.IsNullOrWhiteSpace(text))return new(false,null,null);
      try
      {
        CwMessageTiming.ValidateText(text);
        return new(true,null,actualWpm is double speed
          ?CwMessageTiming.EstimateDuration(text,speed).TotalSeconds:null);
      }
      catch(ArgumentException ex){return new(false,ex.Message,null);}
    }
  }

  // An operator edit survives focus changes and unrelated status polling.
  // Only an acknowledged speed transaction commits the edit.
  internal sealed class CwSpeedDraft
  {
    internal decimal Value {get;private set;}=20m;
    internal double? Actual {get;private set;}
    internal bool Dirty {get;private set;}

    internal void Edit(decimal value){Value=value;Dirty=true;}
    internal void Observe(double actual)
    {
      Actual=actual;
      if(!Dirty)Value=Math.Round((decimal)actual,1);
    }
    internal void AcceptApplied(double actual)
    {
      Dirty=false;
      Observe(actual);
    }
  }
}
