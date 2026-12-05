using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private const int Ft4PayloadSymbols=8;
    private const int Ft4PayloadSearchHz=45;
    private DateTime lastFt4PayloadEndUtc;

    private readonly record struct Ft4PayloadBlock(Complex[] Samples,int Symbol,int Inset,
      int Width,double Rate,double NoisePower,int Axis,DateTime Epoch);
    private readonly record struct Ft4PayloadScore(double Power,bool HasEdges);

    // Non-data-aided frequency measurement, only inside a previously
    // corroborated frame. Unknown payload symbols cannot acquire an axis,
    // start a track, confirm a slot or replace the native CRC identity.
    private AfcObservation EstimateFt4Payload(Complex[] data,DateTime startUtc,
      double rate,int symbol,double selectedHz,double receiverCoordinateHz,AfcObservation invalid)
    {
      if(!ft4FrameConfirmed||!ft4AxisConfirmed||lastFt4SyncUtc==default||ft4TrackedAxis is not (1 or -1))
        return invalid;
      // Check the entire FIR support before consuming an independent
      // payload block. The controller checks CAT chronology again before
      // using the resulting physical IF observation.
      double support=Ft4PayloadSymbols*.048+128/rate+256/(sampleRate/2.0)+80.0/sampleRate;
      if(BuildFt4PayloadBlock(data,startUtc,rate,symbol) is not { } block||
          !TryFt4ApertureCoordinate(block.Epoch,support,receiverCoordinateHz,out _))return invalid;
      var scores=new Ft4PayloadScore[2*Ft4PayloadSearchHz+1];
      int best=-1;
      for(int i=0;i<scores.Length;i++)
      {
        scores[i]=ScoreFt4Payload(block,i-Ft4PayloadSearchHz);
        if(scores[i].HasEdges&&(best<0||scores[i].Power>scores[best].Power))best=i;
      }
      if(best<=0||best>=scores.Length-1)return invalid;
      double peak=scores[best].Power,left=scores[best-1].Power,right=scores[best+1].Power;
      if(peak<left||peak<right)return invalid;
      // A different CFO branch is not evidence for the selected lane even
      // when the strongest branch happens to contain both edge symbols.
      for(int i=0;i<scores.Length;i++)
        if(Math.Abs(i-best)>=12&&scores[i].Power>.92*peak)return invalid;
      double curvature=left-2*peak+right;
      if(curvature>=-1e-18)return invalid;
      double fraction=Math.Clamp(.5*(left-right)/curvature,-.5,.5);
      double sigma=Math.Max(2,Math.Sqrt(block.NoisePower/-curvature));
      if(!double.IsFinite(sigma)||sigma>8)return invalid;
      lastFt4PayloadEndUtc=block.Epoch.AddSeconds(Ft4PayloadSymbols*.048/2);
      // Include both FIR supports in the CAT chronology uncertainty check.
      return new(AfcSignalMode.FT4,block.Epoch,invalid.Generation,
        selectedHz+best-Ft4PayloadSearchHz+fraction,sigma,.84,true,
        WindowSeconds:support,WindowEndUtc:invalid.WindowEndUtc,
        Ft4FrameUtc:ft4FrameUtc,Ft4Axis:ft4TrackedAxis,TargetTrackId:ft4TrackId);
    }

    private Ft4PayloadBlock? BuildFt4PayloadBlock(Complex[] data,DateTime startUtc,double rate,int symbol)
    {
      // After synchronization, isolate the physical four-tone lane before
      // estimating data-symbol frequency. This suppresses leakage from a
      // strong adjacent GFSK waveform into the short symbol correlations.
      const int taps=129;
      double center=ft4TrackedAxis*31.25;
      var lane=FilterChannel(MixChannel(data,center,rate),LowPass(taps,65,rate));
      if(lane.Length<Ft4PayloadSymbols*symbol)return null;
      lane=MixChannel(lane,-center,rate);
      DateTime laneStart=startUtc.AddSeconds((taps-1)/(2*rate));
      DateTime laneEnd=laneStart.AddSeconds(lane.Length/rate);
      int completed=(int)Math.Floor((laneEnd-ft4FrameUtc).TotalSeconds/.048);
      // The 29 payload symbols following each of the first three Costas
      // groups are disjoint from the four-symbol synchronization apertures.
      for(int g=2;g>=0;g--)
      {
        int firstPayload=5+33*g,end=Math.Min(34+33*g,completed);
        int first=end-Ft4PayloadSymbols;
        if(first<firstPayload)continue;
        DateTime begin=ft4FrameUtc.AddSeconds(first*.048);
        if(begin<lastFt4SyncUtc.AddSeconds(.192-.008)||
            (lastFt4PayloadEndUtc!=default && (begin-lastFt4PayloadEndUtc).TotalMilliseconds < -1))continue;
        int index=(int)Math.Round((begin-laneStart).TotalSeconds*rate);
        int count=Ft4PayloadSymbols*symbol;
        if(index<0||index+count>lane.Length)continue;
        int inset=(int)Math.Round(symbol*20.0/96);
        int width=symbol-2*inset;
        var samples=lane.AsSpan(index,count).ToArray();
        double noise=Ft4MatchedNoise(data,rate,width);
        var epoch=laneStart.AddSeconds((index+count*.5)/rate);
        return new(samples,symbol,inset,width,rate,noise,ft4TrackedAxis,epoch);
      }
      return null;
    }

    private static Ft4PayloadScore ScoreFt4Payload(Ft4PayloadBlock block,double hz)
    {
      var rotations=new Complex[4];
      for(int k=0;k<4;k++)
        rotations[k]=Complex.FromPolarCoordinates(1,-2*Math.PI*(hz+block.Axis*k/.048)/block.Rate);
      double total=0;
      bool lower=false,upper=false;
      for(int j=0;j<Ft4PayloadSymbols;j++)
      {
        int start=j*block.Symbol+block.Inset;
        double peak=0,runner=0;
        int winner=0;
        for(int k=0;k<4;k++)
        {
          Complex sum=Complex.Zero,osc=Complex.One;
          for(int i=0;i<block.Width;i++)
          {sum+=block.Samples[start+i]*osc;osc*=rotations[k];}
          double power=sum.Real*sum.Real+sum.Imaginary*sum.Imaginary;
          if(power>peak){runner=peak;peak=power;winner=k;}
          else if(power>runner)runner=power;
        }
        total+=peak;
        if(peak>8*block.NoisePower&&peak>1.5*runner)
        {
          lower|=winner==0;
          upper|=winner==3;
        }
      }
      return new(total,lower&&upper);
    }
  }
}
