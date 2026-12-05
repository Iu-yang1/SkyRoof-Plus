using System;
using System.Collections.Generic;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private readonly List<(DateTime Utc,double Hz)> ft4ReceiverHistory=new();

    private void RecordFt4ReceiverCoordinate(DateTime utc,double coordinate)
    {
      if(!double.IsFinite(coordinate)){ft4ReceiverHistory.Clear();return;}
      if(ft4ReceiverHistory.Count>0&&utc<=ft4ReceiverHistory[^1].Utc)return;
      ft4ReceiverHistory.Add((utc,coordinate));
      ft4ReceiverHistory.RemoveAll(x=>(utc-x.Utc).TotalSeconds>3);
    }

    // The caller provides receiver coordinates at analysis cadence, not
    // exact hardware transition times. A densely sampled change brackets
    // a possible phase/frequency discontinuity. Do not train the sync or
    // payload state on a measurement spanning that bracket. Sparse/offline
    // input still relies on the controller's CAT-window chronology.
    private bool TryFt4ApertureCoordinate(DateTime epoch,double seconds,
      double fallback,out double coordinate)
    {
      coordinate=fallback;
      if(ft4ReceiverHistory.Count<2)return true;
      DateTime start=epoch.AddSeconds(-seconds/2),end=epoch.AddSeconds(seconds/2);
      for(int i=1;i<ft4ReceiverHistory.Count;i++)
      {
        var a=ft4ReceiverHistory[i-1];var b=ft4ReceiverHistory[i];
        if((b.Utc-a.Utc).TotalSeconds>.25)continue;
        if(a.Utc<=epoch&&epoch<b.Utc)coordinate=a.Hz;
        else if(epoch==b.Utc)coordinate=b.Hz;
        if(a.Utc<end&&b.Utc>start&&Math.Abs(a.Hz-b.Hz)>8)return false;
      }
      return true;
    }
  }
}
