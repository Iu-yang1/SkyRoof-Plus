using System.Text.Json;
using SkyRoof.AFC;

internal static class SsbStreamTrial
{
    private const int Rate=48000,Block=12000,Window=36000;
    private const double Nominal=145900000;
    private static readonly DateTime Epoch=new(2026,12,5,0,0,0,DateTimeKind.Utc);
    public sealed record Clip(int Speaker,string Path,int Samples);
    private sealed record Scenario(int Snr,int Drift,int Axis,int Latency);
    private sealed record Result(int Windows,int Qualified,int Correct,int Locked,int AppliedWithin,
        int NoAfcWithin,int Writes,double Squared,double NoAfcSquared,int GapWrites);
    private sealed record Case(Clip Clip,Scenario Scenario,string Variant,Result Result);

    internal static string Run(string manifest)
    {
        var clips=JsonSerializer.Deserialize<Clip[]>(File.ReadAllText(manifest))
            ?? throw new InvalidDataException("Missing SSB clip manifest");
        string folder=Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var cases=new List<Case>();
        foreach(var clip in clips)
        {
            var bytes=File.ReadAllBytes(Path.Combine(folder,clip.Path));
            if(bytes.Length!=clip.Samples*2*sizeof(float))throw new InvalidDataException(clip.Path);
            var iq=new float[clip.Samples*2];
            Buffer.BlockCopy(bytes,0,iq,0,bytes.Length);
            foreach(int snr in new[]{-5,5,15,25})
            foreach(int drift in new[]{0,20})
            foreach(int axis in new[]{-1,1})
            foreach(int latency in new[]{0,250})
            {
                var scenario=new Scenario(snr,drift,axis,latency);
                // Common random numbers permit a paired algorithm comparison.
                foreach(string variant in new[]{"Classical","Voiced","Modulo","Matched","MatchedDense","VoicedDense","ModuloDense","VoicedBridgeDense"})
                    cases.Add(new(clip,scenario,variant,Replay(iq,scenario,variant,clip.Speaker)));
            }
        }
        var groups=cases.GroupBy(x=>new{x.Variant,x.Scenario.Snr,x.Scenario.Drift,x.Scenario.Latency})
            .Select(g=>Summarize(g.Key,g.Select(x=>x.Result).ToArray())).ToArray();
        return JsonSerializer.Serialize(new
        {
            Corpus="Held-out LibriSpeech continuous speech, simulated SSB IF; not over-the-air recording",
            Definition="Operator starts at correct tune; frequency error evaluated at actual CAT readback, not command. 10 Hz tolerance. Phase-continuous residual drift and CAT steps; 1 s mute from 1.5 to 2.5 s. NoAfc is fixed initial tuning. Dense variants use 125 ms analysis cadence, compared to 250 ms for the original variants; compare rates and each variant's own no-AFC baseline, not raw window counts.",
            Speakers=clips.Select(x=>x.Speaker).Distinct().Count(),Clips=clips.Length,Trials=cases.Count,Groups=groups,
            Deployment="Offline evaluation; no new SSB estimator enabled"
        },new JsonSerializerOptions{WriteIndented=true});
    }

    private static object Summarize(object scenario,Result[] rows)
    {
        int n=rows.Sum(x=>x.Windows);
        return new { Scenario=scenario,Trials=rows.Length,Windows=n,Qualified=rows.Sum(x=>x.Qualified),
            Correct=rows.Sum(x=>x.Correct),Locked=rows.Sum(x=>x.Locked),AppliedWithin=rows.Sum(x=>x.AppliedWithin),
            NoAfcWithin=rows.Sum(x=>x.NoAfcWithin),Writes=rows.Sum(x=>x.Writes),GapWrites=rows.Sum(x=>x.GapWrites),
            AppliedRmseHz=Math.Sqrt(rows.Sum(x=>x.Squared)/n),NoAfcRmseHz=Math.Sqrt(rows.Sum(x=>x.NoAfcSquared)/n)};
    }

    private static Result Replay(float[] iq,Scenario scenario,string variant,int seed)
    {
        var dsp=new AfcSignalProcessing(ssbVoicedFallback:variant is "Voiced" or "VoicedDense",ssbModuloConsensus:variant is "Modulo" or "ModuloDense",ssbMatchedHarmonics:variant is "Matched" or "MatchedDense",ssbVoicedBridge:variant=="VoicedBridgeDense");
        var controller=new AfcController();
        controller.Configure(AfcSignalMode.SSB,AfcControlMode.Auto);
        controller.LockHere();
        var timeline=new AfcCatTimeline();
        var commands=new Queue<(int Due,double Hz)>();
        var source=new SpeechSource(iq,scenario,seed);
        var pcm=new float[iq.Length/2];
        double actual=0,requested=0,squared=0,baseline=0;
        int windows=0,qualified=0,correct=0,locked=0,within=0,noAfcWithin=0,writes=0,gapWrites=0;
        int block=variant.EndsWith("Dense",StringComparison.Ordinal)?Block/2:Block;
        double cadence=1000.0*block/Rate;
        int delay=(int)Math.Ceiling(scenario.Latency/cadence);
        for(int b=0;b<pcm.Length/block;b++)
        {
            while(commands.Count>0&&commands.Peek().Due<=b)actual=commands.Dequeue().Hz;
            DateTime start=Epoch.AddMilliseconds(b*cadence),end=start.AddMilliseconds(cadence);
            timeline.RecordReadback((long)(Nominal+actual),start);
            for(int j=0;j<block;j++)
                pcm[b*block+j]=source.Next(b*block+j,actual);
            int count=Math.Min((b+1)*block,Window);
            if(count<Window)continue;
            var obs=dsp.Analyze(pcm.AsSpan((b+1)*block-count,count),AfcSignalMode.SSB,
                end.AddSeconds(-count/(2.0*Rate)),1,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
                endSample:(b+1)*block,receiverCoordinateHz:-scenario.Axis*actual);
            bool aligned=timeline.TryWindowReadback(obs.SampleUtc,obs.WindowSeconds,out long cat,out double uncertainty);
            if(aligned&&obs.HasRelativeReference&&!obs.Ambiguous&&obs.Confidence>=.6&&obs.RelativeReferenceUtc!=default&&
                timeline.TryReadbackAt(obs.RelativeReferenceUtc,out long previous))
            {
                qualified++;
                double expected=scenario.Axis*(scenario.Drift*(obs.SampleUtc-obs.RelativeReferenceUtc).TotalSeconds-(cat-previous));
                if(Math.Abs(obs.IfOffsetHz-expected)<=10)correct++;
            }
            controller.Observe(obs,new AfcObservationContext(cat,scenario.Axis,2000,20,1,false,
                CatReadbackIsTimeAligned:aligned,UseRfResidual:true,ModelRfHz:Nominal,
                CatUncertaintyHz:uncertainty,AllowSsbRelative:true));
            controller.Tick(end);
            double truth=scenario.Drift*(end-Epoch).TotalSeconds,error=actual-truth;
            windows++;squared+=error*error;baseline+=truth*truth;
            if(Math.Abs(error)<=10)within++;
            if(Math.Abs(truth)<=10)noAfcWithin++;
            if(controller.Snapshot.State==AfcLockState.Locked)locked++;
            double target=Math.Round(controller.GetRxCorrectionAt(end,timeline.EstimatedLatencySeconds,false));
            if(target==requested)continue;
            requested=target;writes++;
            if((start-Epoch).TotalSeconds>=2&&(start-Epoch).TotalSeconds<2.5)gapWrites++;
            timeline.RecordRequest((long)(Nominal+target),end,AfcCatWriteSource.Afc);
            commands.Enqueue((b+1+delay,target));
        }
        return new(windows,qualified,correct,locked,within,noAfcWithin,writes,squared,baseline,gapWrites);
    }

    private sealed class SpeechSource
    {
        private readonly float[] iq;
        private readonly Scenario scenario;
        private readonly Random rng;
        private readonly double noise;
        private double phase;
        internal SpeechSource(float[] iq,Scenario scenario,int seed)
        {
            this.iq=iq;this.scenario=scenario;
            rng=new Random(seed);
            noise=Math.Sqrt(iq.Average(x=>(double)x*x)*(Rate/2/2400.0)/Math.Pow(10,scenario.Snr/10.0));
        }
        internal float Next(int i,double actual)
        {
            double t=i/(double)Rate;
            phase+=2*Math.PI*(12000+scenario.Axis*(scenario.Drift*t-actual))/Rate;
            double value=iq[2*i]*Math.Cos(phase)-scenario.Axis*iq[2*i+1]*Math.Sin(phase);
            if(t>=1.5&&t<2.5)value=0;
            return (float)(value+noise*Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble()));
        }
    }
}
