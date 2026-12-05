using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.AFC
{
  // Each candidate has an independent frequency/rate covariance and ID.
  public sealed class AfcToneTrackBank
  {
    private sealed class Track
    {
      internal readonly long Id;
      internal readonly AfcResidualKalman Filter = new(9,15);
      internal AfcCwEnvelope? Envelope;
      internal Track(long id) { Id=id; }
    }

    private readonly List<Track> tracks = new();
    private long nextId;
    private long? selectedId;
    private DateTime lastUtc;
    private double lastReceiverCoordinate=double.NaN;
    private readonly List<(DateTime Utc,double Hz)> receiverHistory=new();
    public double SearchHalfWidth(DateTime utc)
    {
      var track=tracks.FirstOrDefault(t=>t.Id==selectedId);
      return track?.Filter.Predict(utc) is { } p
        ? Math.Clamp(4*Math.Sqrt(p.FrequencyVariance),55,300) : 55;
    }
    public long? SelectedId => selectedId;
    public bool SelectedAmbiguous { get; private set; }
    public int Count => tracks.Count;

    public void Reset()
    {
      tracks.Clear(); selectedId=null; nextId=0; lastUtc=default; SelectedAmbiguous=false;
      lastReceiverCoordinate=double.NaN;
      receiverHistory.Clear();
    }

    public AfcObservation? Update(DateTime utc, double hint, bool hasPrediction,
      IReadOnlyList<AfcObservation> observations,double receiverCoordinateHz=double.NaN,
      AfcTrackingHintTimeline? trackingTimeline=null)
    {
      if(lastUtc!=default && utc<=lastUtc) return null;
      lastUtc=utc;
      SelectedAmbiguous=false;
      AdvanceReceiverCoordinate(utc,hint,hasPrediction,receiverCoordinateHz);
      var aligned=AlignCandidates(utc,observations,receiverCoordinateHz,trackingTimeline);
      var candidates=aligned.Select(x=>x.Observation).ToArray();
      int n=tracks.Count,m=candidates.Length;
      var costs=new double[n,m+n];
      for(int i=0;i<n;i++)
      {
        var forecast=tracks[i].Filter.Predict(utc) ?? throw new InvalidOperationException("Track epoch must precede association.");
        for(int j=0;j<m;j++)
        {
          double lag=ObservationLag(utc,candidates[j]);
          double d=candidates[j].IfOffsetHz+aligned[j].Translation-forecast.FrequencyAtLag(lag);
          double variance=forecast.VarianceAtLag(lag)+candidates[j].SigmaHz*candidates[j].SigmaHz+
            tracks[i].Filter.ProcessNoise*lag*lag*lag/3;
          double nis=d*d/Math.Max(1,variance);
          // The optional envelope feature can distinguish independently
          // keyed carriers only in overlapping, varying, time-aligned
          // segments. It never overrides the physical frequency gate.
          double identity=tracks[i].Envelope?.Distance(candidates[j].Envelope)??0;
          costs[i,j]=nis<=16?nis+identity:1e6;
        }
        for(int j=m;j<m+n;j++) costs[i,j]=16;
      }
      int[] assignment=Assign(costs);
      var consumed=new bool[m];
      var crossing=FindUnresolvedCrossing(utc,candidates,assignment);
      var matches=new Dictionary<long,(AfcObservation Observation,double CurrentIfHz)>();
      for(int i=0;i<n;i++)
      {
        int j=assignment[i];
        if(j<0||j>=m||costs[i,j]>=16) continue;
        consumed[j]=true;
        if(crossing[i])continue;
        double probability=AssociationProbability(costs,i,j,m,n);
        // PDA likelihood is conditional on feasible local associations,
        // not a calibrated probability of detection. For the selected ID
        // hold rather than average two distinct targets at a crossing.
        if(tracks[i].Id==selectedId && probability<.73)
        { SelectedAmbiguous=true; continue; }
        var candidate=candidates[j];
        double sigma=Math.Max(1,candidate.SigmaHz)/Math.Sqrt(Math.Max(.05,probability));
        if(tracks[i].Filter.Update(utc,candidate.IfOffsetHz+aligned[j].Translation,sigma,.5,25,ObservationLag(utc,candidate)))
        {
          tracks[i].Envelope=candidate.Envelope;
          matches[tracks[i].Id]=(candidate with { SigmaHz=sigma },
            candidate.IfOffsetHz+aligned[j].Translation);
        }
      }
      for(int j=0;j<m&&tracks.Count<16;j++)
      {
        if(consumed[j]) continue;
        var track=new Track(++nextId);
        if(!track.Filter.Update(utc,candidates[j].IfOffsetHz+aligned[j].Translation,Math.Max(1,candidates[j].SigmaHz),
            measurementLagSeconds:ObservationLag(utc,candidates[j]))) continue;
        track.Envelope=candidates[j].Envelope;
        tracks.Add(track);
        matches[track.Id]=(candidates[j],candidates[j].IfOffsetHz+aligned[j].Translation);
      }
      if(!selectedId.HasValue)
      {
        // The acquisition hint is in the current receiver coordinate. Keep
        // the original observation for RF epoch conversion, but compare its
        // translated IF to the hint when choosing the initial track.
        var near=tracks.Where(t=>matches.TryGetValue(t.Id,out var v)&&Math.Abs(v.CurrentIfHz-hint)<=55)
          .OrderBy(t=>Math.Abs(matches[t.Id].CurrentIfHz-hint)).ToArray();
        if(near.Length>0 && (near.Length==1 ||
            Math.Abs(matches[near[1].Id].CurrentIfHz-hint)-Math.Abs(matches[near[0].Id].CurrentIfHz-hint)>8))
          selectedId=near[0].Id;
        else if(near.Length>1)SelectedAmbiguous=true;
      }
      if(selectedId is not long id || !matches.TryGetValue(id,out var match))return null;
      var selected=match.Observation;
      // An unresolved crossing has no unique frequency identity. Keep
      // both tracks alive, but don't feed their blended carrier to CAT.
      var own=tracks.First(t=>t.Id==id).Filter.Predict(utc);
      if(own is { } target && tracks.Any(t=>t.Id!=id &&
          t.Filter.Predict(utc) is { } other &&
          Math.Abs(other.FrequencyHz-target.FrequencyHz)<=Math.Max(6,2*selected.SigmaHz)))
      { SelectedAmbiguous=true; return null; }
      return selected;
    }

    private readonly record struct AlignedCandidate(AfcObservation Observation,double Translation);

    private AlignedCandidate[] AlignCandidates(DateTime utc,IReadOnlyList<AfcObservation> observations,double coordinate,
      AfcTrackingHintTimeline? trackingTimeline)
    {
      var result=new List<AlignedCandidate>();
      if(double.IsFinite(coordinate))
      {
        receiverHistory.Add((utc,coordinate));
        receiverHistory.RemoveAll(x=>(utc-x.Utc).TotalSeconds>3);
      }
      else receiverHistory.Clear();
      foreach(var observation in observations)
      {
        if(!observation.HasAbsoluteReference||observation.Ambiguous||
            !double.IsFinite(observation.IfOffsetHz)||!double.IsFinite(observation.SigmaHz)||observation.SigmaHz<=0)continue;
        double? Translate(AfcObservation observationAtEpoch)
        {
          if(trackingTimeline!=null&&trackingTimeline.TryTranslate(observationAtEpoch.SampleUtc,
              observationAtEpoch.WindowSeconds,observationAtEpoch.SigmaHz,utc,coordinate,out var known))
            return known;
          return ReceiverTranslation(observationAtEpoch,coordinate);
        }
        if(Translate(observation) is not { } shift)continue;
        // Envelope support can extend beyond the FFT aperture. Suppress
        // this optional identity feature across a CAT coordinate transition.
        var candidate=observation;
        if(candidate.Envelope is { } envelope &&
           Translate(candidate with { SampleUtc=envelope.CenterUtc,
             WindowSeconds=envelope.SupportSeconds }) is null)
          candidate=candidate with { Envelope=null };
        result.Add(new(candidate,shift));
        if(result.Count>=16)break;
      }
      return result.ToArray();
    }

    // Coordinate samples describe the receiver at each analysis callback,
    // not an exact CAT transition instant. A transition bracket intersecting
    // a measurement aperture is ambiguous; do not assimilate that mixture.
    // Stable older apertures are translated to the current IF coordinate.
    private double? ReceiverTranslation(AfcObservation observation,double current)
    {
      if(receiverHistory.Count<2||!double.IsFinite(current))return 0;
      double half=Math.Max(0,observation.WindowSeconds)*.5;
      var start=observation.SampleUtc.AddSeconds(-half);
      var end=observation.SampleUtc.AddSeconds(half);
      double atSample=receiverHistory[0].Hz;
      for(int i=1;i<receiverHistory.Count;i++)
      {
        var a=receiverHistory[i-1];var b=receiverHistory[i];
        if(b.Utc<=observation.SampleUtc)atSample=b.Hz;
        if(half>0&&a.Utc<end&&b.Utc>start&&
            Math.Abs(b.Hz-a.Hz)>Math.Max(8,3*observation.SigmaHz))return null;
      }
      return current-atSample;
    }

    private static double ObservationLag(DateTime associationUtc,AfcObservation observation)
      => Math.Max(0,(associationUtc-observation.SampleUtc).TotalSeconds);

    private void AdvanceReceiverCoordinate(DateTime utc,double hint,bool hasPrediction,double receiverCoordinateHz)
    {
      // Translate IF tracks by actual receiver motion, not their own
      // filtered target innovation. Otherwise a wrong RF prediction
      // moves every competing track toward the same wrong association.
      if(double.IsFinite(receiverCoordinateHz))
      {
        if(double.IsFinite(lastReceiverCoordinate))
          foreach(var track in tracks)track.Filter.TranslateFrequency(receiverCoordinateHz-lastReceiverCoordinate);
        lastReceiverCoordinate=receiverCoordinateHz;
      }
      else if(hasPrediction)
      {
        // Compatibility for offline clients without a receiver coordinate.
        if(tracks.FirstOrDefault(t=>t.Id==selectedId)?.Filter.Predict(utc) is { } predicted)
          foreach(var track in tracks)track.Filter.TranslateFrequency(hint-predicted.FrequencyHz);
        lastReceiverCoordinate=double.NaN;
      }
      tracks.RemoveAll(t=>t.Filter.Estimate is not { } e || (utc-e.Utc).TotalSeconds>10);
      if(selectedId.HasValue && tracks.All(t=>t.Id!=selectedId)) selectedId=null;
    }

    private bool[] FindUnresolvedCrossing(DateTime utc,AfcObservation[] candidates,int[] assignment)
    {
      // Detect unresolved crossings BEFORE assimilation. Updating the rival
      // with a blended peak while holding only the selected track corrupts
      // its rate and makes the next GNN assignment self-reinforcing.
      var crossing=new bool[tracks.Count];
      int selectedIndex=tracks.FindIndex(t=>t.Id==selectedId);
      if(selectedIndex>=0 && tracks[selectedIndex].Filter.Predict(utc) is { } crossingTarget)
      {
        int assigned=assignment[selectedIndex];
        double resolution=assigned>=0&&assigned<candidates.Length?Math.Max(6,2*candidates[assigned].SigmaHz):6;
        for(int k=0;k<tracks.Count;k++)
        {
          if(k==selectedIndex||tracks[k].Filter.Predict(utc) is not { } rival)continue;
          bool unresolved=Math.Abs(rival.FrequencyHz-crossingTarget.FrequencyHz)<=resolution;
          // A delayed FFT aperture can contain a crossing which has already
          // separated at the analysis callback. Compare predictions over the
          // actual assigned measurement supports before updating either ID.
          int rivalAssigned=assignment[k];
          if(assigned>=0&&assigned<candidates.Length)
            unresolved|=CrossesAperture(utc,crossingTarget,rival,candidates[assigned]);
          if(rivalAssigned>=0&&rivalAssigned<candidates.Length&&rivalAssigned!=assigned)
            unresolved|=CrossesAperture(utc,crossingTarget,rival,candidates[rivalAssigned]);
          if(!unresolved)continue;
          crossing[k]=crossing[selectedIndex]=true;
        }
        SelectedAmbiguous=crossing[selectedIndex];
      }
      return crossing;
    }

    private static bool CrossesAperture(DateTime utc,AfcResidualEstimate target,
      AfcResidualEstimate rival,AfcObservation observation)
    {
      double lag=ObservationLag(utc,observation);
      double half=Math.Max(0,observation.WindowSeconds)*.5;
      double signedEarly=target.FrequencyAtLag(lag+half)-rival.FrequencyAtLag(lag+half);
      double signedLate=target.FrequencyAtLag(Math.Max(0,lag-half))-rival.FrequencyAtLag(Math.Max(0,lag-half));
      double separation=signedEarly*signedLate<=0?0:Math.Min(Math.Abs(signedEarly),Math.Abs(signedLate));
      return separation<=Math.Max(6,2*observation.SigmaHz);
    }

    private static double AssociationProbability(double[,] costs,int i,int j,int m,int n)
    {
      double match=Math.Exp(-.5*costs[i,j]), row=match+Math.Exp(-8), col=match+Math.Exp(-8);
      for(int k=0;k<m;k++) if(k!=j&&costs[i,k]<16) row+=Math.Exp(-.5*costs[i,k]);
      for(int k=0;k<n;k++) if(k!=i&&costs[k,j]<16) col+=Math.Exp(-.5*costs[k,j]);
      return Math.Min(match/row,match/col);
    }

    // Rectangular Hungarian assignment with missed-detection dummy columns.
    private static int[] Assign(double[,] cost)
    {
      int n=cost.GetLength(0),m=cost.GetLength(1);
      var u=new double[n+1];var v=new double[m+1];
      var p=new int[m+1];var way=new int[m+1];
      for(int i=1;i<=n;i++)
      {
        p[0]=i;int j0=0;
        var min=new double[m+1];Array.Fill(min,double.PositiveInfinity);
        var used=new bool[m+1];
        do
        {
          used[j0]=true;int i0=p[j0],j1=0;double delta=double.PositiveInfinity;
          for(int j=1;j<=m;j++)if(!used[j])
          {
            double cur=cost[i0-1,j-1]-u[i0]-v[j];
            if(cur<min[j]){min[j]=cur;way[j]=j0;}
            if(min[j]<delta){delta=min[j];j1=j;}
          }
          for(int j=0;j<=m;j++)
            if(used[j]){u[p[j]]+=delta;v[j]-=delta;}else min[j]-=delta;
          j0=j1;
        }while(p[j0]!=0);
        do{int j1=way[j0];p[j0]=p[j1];j0=j1;}while(j0!=0);
      }
      var result=new int[n];Array.Fill(result,-1);
      for(int j=1;j<=m;j++)if(p[j]>0)result[p[j]-1]=j-1;
      return result;
    }
  }
}
