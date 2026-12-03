namespace SkyRoof
{
  internal sealed record IcomScopeHardwareFilter(byte Scope, long DialHz, byte Mode, byte Fil,
    bool Data, int WidthHz)
  {
    internal int? Pbt1 { get; init; }
    internal int? Pbt2 { get; init; }
    internal int? Pitch { get; init; }
    internal DateTime CapturedUtc { get; init; }
    internal string ModeName => Mode switch
    {
      0 => Data ? "LSB-D" : "LSB", 1 => Data ? "USB-D" : "USB",
      2 => Data ? "AM-D" : "AM", 3 => "CW", 4 => "RTTY",
      5 => Data ? "FM-D" : "FM", 7 => "CW-R", 8 => "RTTY-R",
      0x17 => "DV", 0x22 => "DD", _ => $"MODE {Mode:X2}"
    };
    internal byte? CenterType { get; init; }
    internal byte? MarkerType { get; init; }
    internal bool HasModeledPbt => Mode is 0 or 1 or 2 && Pbt1.HasValue && Pbt2.HasValue;
    internal int? PitchHz => Pitch is int raw ? 300+5*(int)Math.Round(120.0*raw/255,MidpointRounding.AwayFromZero) : null;
    internal bool IsFresh(DateTime now) => now >= CapturedUtc && now-CapturedUtc <= TimeSpan.FromSeconds(4);
    internal bool TryBand(long offset, out IcomScopeRxPassband band)
    {
      band = default;
      if (WidthHz <= 0 || DialHz <= 0) return false;
      long center = DialHz + offset + (Mode == 0 ? -1500 : Mode == 1 ? 1500 : 0);
      long low = center - WidthHz/2, high=low+WidthHz;
      if(HasModeledPbt && Pbt1 is int first && Pbt2 is int second)
      {
        // The two shifted rectangular IF passbands intersect. This is an
        // engineering model of the normalized control, not measured edges.
        int quantum=Mode==2?200:50;
        int Shift(int raw) => (Mode==0?-1:1)*quantum*(int)Math.Round(
          (raw-128)*WidthHz/(254.0*quantum),MidpointRounding.AwayFromZero);
        int a=Shift(first),b=Shift(second);
        low+=Math.Max(a,b); high+=Math.Min(a,b);
      }
      if(low<=0 || high<=low) return false;
      band = new(low, high);
      return true;
    }
    // CENTER is only reanchored when the scope explicitly reports carrier
    // point, or its filter-center offset is known from the nominal model.
    internal long LiveDial(IcomScopeGeometry geometry)
    {
      if(!geometry.IsValid || geometry.RawMode!=(byte)IcomScopeMode.Center) return DialHz;
      if(CenterType==2) return geometry.CenterFrequencyHz;
      if(CenterType==0 && Mode is 0 or 1 && Pbt1==128 && Pbt2==128)
        return geometry.CenterFrequencyHz+(Mode==0?1500:-1500);
      return DialHz;
    }

    internal static int? Bcd(ReadOnlySpan<byte> bytes)
    {
      int result=0;
      foreach(byte b in bytes)
      {
        if ((b>>4)>9 || (b&15)>9) return null;
        result=result*100+(b>>4)*10+(b&15);
      }
      return result;
    }
    internal static int DecodeWidth(byte mode, byte fil, byte? code)
    {
      if (fil is <1 or >3) return 0;
      // Fixed FM IF settings, not a measured frequency response.
      if (mode==5) return fil switch {1=>15000,2=>10000,_=>7000};
      if (code is not byte raw) return 0;
      int? decoded=Bcd(new byte[]{raw});
      if (decoded is not int n) return 0;
      if (mode==2) return n<=49 ? 200*(n+1) : 0;
      if (mode is not (0 or 1 or 3 or 4 or 7 or 8) || n>(mode is 4 or 8 ? 31:40)) return 0;
      return n<10 ? 50*(n+1) : 600+100*(n-10);
    }
  }

  // Single outstanding read on the existing authenticated LAN owner.
  // Never select a different VFO or send a filter write. Identity is
  // checked at both ends of the survey before publishing a snapshot.
  internal sealed class IcomScopeFilterSurvey
  {
    private readonly IcomRadioProfile profile;
    internal IcomScopeFilterSurvey(IcomRadioProfile profile) => this.profile=profile;
    private static readonly byte[][] Commands =
    [
      [0x07,0xD2], [0x04], [0x1A,0x06], [0x1A,0x03],
      [0x14,0x07], [0x14,0x08], [0x14,0x09], [0x03],
      [0x04], [0x1A,0x06], [0x27,0x1C], [0x27,0x20], [0x07,0xD2]
    ];
    private static readonly int[] Sizes=[1,2,2,1,2,2,2,5,2,2,1,1,1];
    private readonly byte[]?[] values=new byte[]?[Commands.Length];
    private byte[] Command => step==11 && profile.Model=="IC-705" ? [0x1A,0x05,0x01,0x76] : Commands[step];
    private int step;
    private DateTime sent,next;
    private bool pending, reuseWidth, forceRefresh;
    private int refreshRequested;
    internal void RequestRefresh() => Interlocked.Exchange(ref refreshRequested,1);
    private IcomScopeHardwareFilter? latest;
    internal IcomScopeHardwareFilter? Latest => Volatile.Read(ref latest);

    internal byte[]? Next(byte address,DateTime now)
    {
      if(pending)
      {
        if(now-sent<TimeSpan.FromMilliseconds(350)) return null;
        Advance(now);
      }
      if(now<next) return null;
      if(step==0)
      {
        forceRefresh=Interlocked.Exchange(ref refreshRequested,0)!=0;
        reuseWidth=false;
        if(!profile.MayUseMainSubScope) step=1;
      }
      byte[] command=Command;
      byte[] query=new byte[command.Length+5];
      query[0]=query[1]=0xFE; query[2]=address; query[3]=0xE0;
      command.CopyTo(query,4); query[^1]=0xFD;
      sent=now; pending=true;
      return query;
    }

    // The serial owner has already matched the configured CI-V address.
    internal static void ObserveSerialReply(IcomScopeFilterSurvey survey,string? reply,DateTime now)
    {
      if(string.IsNullOrEmpty(reply) || reply.StartsWith("RPRT ",StringComparison.Ordinal)) return;
      try
      {
        byte[] frame=Convert.FromHexString(reply);
        if(frame.Length>=6) survey.Observe(frame,frame[3],now);
      }
      catch(FormatException ex) { Serilog.Log.Debug(ex,"Invalid filter reply from SkyCAT"); }
    }

    internal void Observe(ReadOnlySpan<byte> payload,byte address,DateTime now)
    {
      if(!pending || now-sent>=TimeSpan.FromMilliseconds(350)) return;
      byte[] command=Command;
      int size=command.Length+Sizes[step]+5;
      while(payload.Length>=6)
      {
        int start=payload.IndexOf((byte)0xFE);
        if(start<0) return;
        payload=payload[start..];
        if(payload.Length<6) return;
        if(payload[1]!=0xFE) {payload=payload[1..];continue;}
        int end=payload.IndexOf((byte)0xFD);
        if(end<0) return;
        var frame=payload[..(end+1)]; payload=payload[(end+1)..];
        bool extended=step==7 && profile.Model=="IC-905" && frame.Length==size+1;
        if((frame.Length!=size && !extended) || frame[2]!=0xE0 || frame[3]!=address ||
           !frame.Slice(4,command.Length).SequenceEqual(command)) continue;
        values[step]=frame.Slice(4+command.Length,frame.Length-5-command.Length).ToArray();
        Advance(now);
        return;
      }
    }

    private void Advance(DateTime now)
    {
      pending=false; next=now.AddMilliseconds(80);
      step++;
      if(step==3) SelectWidthRead();
      if(reuseWidth && step==10) step=12;
      if(step<Commands.Length && (profile.MayUseMainSubScope || step!=12)) return;
      Finish(now);
    }

    private (byte Scope,byte Mode,byte Fil,bool Data)? Identity(bool end)
    {
      byte scope=0;
      if(profile.MayUseMainSubScope)
      {
        if(values[end?12:0] is not {Length:1} receiver || receiver[0]>1) return null;
        scope=receiver[0];
      }
      if(values[end?8:1] is not {Length:2} mode ||
         values[end?9:2] is not {Length:2} data || data[0]>1) return null;
      byte fil=data[0]==1?data[1]:mode[1];
      if(mode[1] is <1 or >3 || fil is <1 or >3) return null;
      return (scope,mode[0],fil,data[0]==1);
    }

    private static (byte Scope,byte Mode,byte Fil,bool Data) Key(IcomScopeHardwareFilter filter) =>
      (filter.Scope,filter.Mode,filter.Fil,filter.Data);

    private void SelectWidthRead()
    {
      if(Latest is not { WidthHz:>0 } old) return;
      var identity=Identity(false);
      if(identity.HasValue && identity.Value!=Key(old))
      {
        Volatile.Write(ref latest,null);
        return;
      }
      // A missing identity reply cannot revoke an already confirmed IF width.
      // Do not query width again until the receiver identity changes or SYNC.
      if(!forceRefresh || !identity.HasValue)
      {
        reuseWidth=true;
        step=7;
      }
    }

    private void Finish(DateTime now)
    {
      var old=Latest;
      var end=Identity(true);
      if(old!=null && end.HasValue && end.Value!=Key(old))
        Volatile.Write(ref latest,null);
      var candidate=Complete(now);
      if(candidate is { WidthHz:>0 })
        Volatile.Write(ref latest,candidate);
      Array.Clear(values); step=0;
      next=now.AddMilliseconds(Latest is {WidthHz:>0}?2000:400);
    }
    }

    private IcomScopeHardwareFilter? Complete(DateTime now)
    {
      byte scope=0;
      if(profile.MayUseMainSubScope)
      {
        if(values[0] is not {Length:1} a || values[12] is not {Length:1} b ||
           a[0]>1 || a[0]!=b[0]) return null;
        scope=a[0];
      }
      if(values[1] is not {Length:2} mode || values[8] is not {Length:2} endMode ||
         !mode.AsSpan().SequenceEqual(endMode) || mode[1] is <1 or >3 ||
         values[2] is not {Length:2} data || values[9] is not {Length:2} endData ||
         !data.AsSpan().SequenceEqual(endData) || data[0]>1 ||
         values[7] is not byte[] freq || !IcomCivFrequencyCodec.TryDecode(freq,out long hz) || hz<=0)
        return null;
      byte fil=data[0]==1 ? data[1]:mode[1];
      if(fil is <1 or >3) return null;
      int? Level(int index)
      {
        int? n=values[index] is byte[] v ? IcomScopeHardwareFilter.Bcd(v):null;
        return n is >=0 and <=255 ? n:null;
      }
      if(reuseWidth && Latest is {WidthHz:>0} old &&
        Key(old)==(scope,mode[0],fil,data[0]==1))
        return old with { DialHz=hz };
      return new(scope,hz,mode[0],fil,data[0]==1,
        IcomScopeHardwareFilter.DecodeWidth(mode[0],fil,values[3]?[0]))
        { Pbt1=Level(4), Pbt2=Level(5), Pitch=Level(6), CapturedUtc=now,
          CenterType=values[10] is {Length:1} c && c[0]<=2 ? c[0]:null,
          MarkerType=values[11] is {Length:1} m && m[0]<=1 ? m[0]:null };
    }
  }
}
