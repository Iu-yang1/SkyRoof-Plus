using System.Diagnostics;
using System.Text.Json;
using SkyRoof.AFC;

internal static class BurstTrial
{
    private const int Rate=48000,Block=1200;
    private const double Nominal=145900000;
    private static readonly DateTime Epoch=new(2026,12,5,0,0,0,DateTimeKind.Utc);
    private static readonly int[] Durations={150,300,500,1000,2000,3000};
    private sealed record Scenario(string Mode,int Strength,int DurationMs,int LatencyMs,int InterferenceDb,bool TargetPresent,int OffsetSpanHz);
    private sealed record Result(double? PresenceMs,double? EstimateMs,double? SoftwareMs,double? RequestMs,double? AppliedMs,
        int OnSamples,int GoodSamples,int BaselineSamples,int HardwareGoodSamples,int SoftwareSamples,int WrongSoftwareSamples,
        int Writes,int WrongWrites,int PostBurstWrites,int FalsePresence,int FalseCandidates,double Squared,double HardwareSquared,double NoAfcSquared,double DspMs,string CatTrace);
    private sealed record ReplayCase(Scenario Scenario,int Seed,float[]? Speech=null);
    private sealed record Clip(int Speaker,string Path,int Samples);

    internal static string Run(string mode,int latency)
    {
        if(mode is not ("CW" or "FM" or "SSB" or "Pilot"))throw new ArgumentException(nameof(mode));
        var groups=new List<object>();
        int[] strengths=mode is "CW" or "Pilot"?new[]{15,25,40}:new[]{-5,5,20};
        foreach(int duration in Durations)
        foreach(int strength in strengths)
        foreach(int span in mode is "SSB"?new[]{0}:new[]{80,1000})
        {
            var scenario=new Scenario(mode,strength,duration,latency,-100,true,span);
            AddPair(groups,Enumerable.Range(0,4).Select(i=>new ReplayCase(scenario,20261205+i)).ToArray());
        }
        foreach(int duration in new[]{300,1000,3000})
        foreach(int interference in new[]{-100,10})
        foreach(bool present in new[]{false,true})
        {
            var scenario=new Scenario(mode,strengths[1],duration,latency,interference,present,80);
            AddPair(groups,Enumerable.Range(0,4).Select(i=>new ReplayCase(scenario,20261305+i)).ToArray());
        }
        return Report(groups,"Synthetic IF, random sub-block onset, matched seeds and physical CAT delay");
    }

    internal static string RunSpeech(string manifest)
    {
        var clips=JsonSerializer.Deserialize<Clip[]>(File.ReadAllText(manifest))??throw new InvalidDataException(manifest);
        string folder=Path.GetDirectoryName(Path.GetFullPath(manifest))??throw new InvalidDataException(manifest);
        var signals=clips.GroupBy(c=>c.Speaker).Select(g=>g.First()).Take(8).Select(c=>
        {
            var bytes=File.ReadAllBytes(Path.Combine(folder,c.Path));
            var iq=new float[bytes.Length/sizeof(float)];
            Buffer.BlockCopy(bytes,0,iq,0,bytes.Length);
            return (c.Speaker,iq);
        }).ToArray();
        var groups=new List<object>();
        foreach(int duration in Durations)
        foreach(int snr in new[]{5,20})
        {
            var scenario=new Scenario("SSB",snr,duration,250,-100,true,0);
            AddPair(groups,signals.Select(c=>new ReplayCase(scenario,c.Speaker,c.iq)).ToArray());
        }
        return Report(groups,"Independent LibriSpeech speaker clips, simulated SSB IF; relative drift only");
    }

    private static string Report(List<object> groups,string source)=>JsonSerializer.Serialize(new
    {
        Source=source,Definition="25 ms physical blocks. Onset randomized below a block; measure only inside actual transmission. Confirmed reference and all three production presets share the noise, offsets, key phase and modulation. SSB speech starts correctly tuned: no absolute truth claim, evaluate differential drift. Pilot uses a distinguishable CW reference. Estimate time conditional on a qualified correct measurement; software and CAT applied timestamps refer to subsequent blocks, not requests. Effective time is sample-weighted within burst, including failed captures. Software correction is an ideal causal frequency allocation replay, not acoustic output or physical hardware verification. NoAfc holds initial tuning. Report false presence/candidates and software actions in target-absent trials separately.",
        Groups=groups
    },new JsonSerializerOptions{WriteIndented=true});

    private static void AddPair(List<object> groups,ReplayCase[] cases)
    {
        if(cases.Length==0)return;
        var reference=cases.Select(c=>Replay(c,null)).ToArray();
        groups.Add(Summarize(cases[0].Scenario,"ConfirmedReference",reference));
        foreach(var preset in new[]{AfcAcquisitionPreset.Adaptive,AfcAcquisitionPreset.Fast,AfcAcquisitionPreset.Sensitive})
        {
            var production=cases.Select(c=>Replay(c,preset)).ToArray();
            for(int i=0;i<cases.Length;i++)
                if(reference[i].CatTrace!=production[i].CatTrace)
                    throw new InvalidDataException($"Confirmed CAT path changed: {cases[i].Scenario}, seed {cases[i].Seed}; Reference={reference[i].CatTrace}, {preset}={production[i].CatTrace}");
            groups.Add(Summarize(cases[0].Scenario,preset.ToString(),production));
        }
    }

    private static object Distribution(IEnumerable<double?> values)
    {
        var sorted=values.Where(x=>x.HasValue).Select(x=>x.GetValueOrDefault()).Order().ToArray();
        double? Q(double p)=>sorted.Length==0?null:sorted[(int)Math.Ceiling(sorted.Length*p)-1];
        return new{Count=sorted.Length,P50=Q(.5),P95=Q(.95)};
    }

    private static object Summarize(Scenario scenario,string variant,Result[] rows)
    {
        int samples=rows.Sum(x=>x.OnSamples);
        double? Fraction(int n)=>samples==0?null:n/(double)samples;
        double? Rmse(double n)=>samples==0?null:Math.Sqrt(n/samples);
        return new {Scenario=scenario,Variant=variant,Trials=rows.Length,ConfirmedCatTraceParity=true,
            Presence=Distribution(rows.Select(x=>x.PresenceMs)),Estimate=Distribution(rows.Select(x=>x.EstimateMs)),
            SoftwareApplied=Distribution(rows.Select(x=>x.SoftwareMs)),CatRequest=Distribution(rows.Select(x=>x.RequestMs)),
            CatApplied=Distribution(rows.Select(x=>x.AppliedMs)),OnSamples=samples,
            EffectiveFraction=Fraction(rows.Sum(x=>x.GoodSamples)),HardwareFraction=Fraction(rows.Sum(x=>x.HardwareGoodSamples)),
            NoAfcFraction=Fraction(rows.Sum(x=>x.BaselineSamples)),SoftwareSamples=rows.Sum(x=>x.SoftwareSamples),
            WrongSoftwareSamples=rows.Sum(x=>x.WrongSoftwareSamples),Writes=rows.Sum(x=>x.Writes),
            WrongWrites=rows.Sum(x=>x.WrongWrites),PostBurstWrites=rows.Sum(x=>x.PostBurstWrites),
            FalsePresenceFrames=rows.Sum(x=>x.FalsePresence),FalseCandidateFrames=rows.Sum(x=>x.FalseCandidates),
            RmseHz=Rmse(rows.Sum(x=>x.Squared)),HardwareRmseHz=Rmse(rows.Sum(x=>x.HardwareSquared)),
            NoAfcRmseHz=Rmse(rows.Sum(x=>x.NoAfcSquared)),DspMs=rows.Sum(x=>x.DspMs)};
    }

    private sealed class Source
    {
        private readonly ReplayCase replay;
        private readonly Random rng;
        private readonly double phase0,keyPhase,amplitude,noise;
        private double phase,otherPhase;
        internal int Onset {get;}
        internal int End {get;}
        internal int Axis {get;}
        internal double Center {get;}
        internal double Offset {get;}
        internal double Drift {get;}
        internal AfcSignalMode Mode {get;}
        internal bool Pilot {get;}
        internal double Tolerance=>Mode==AfcSignalMode.FM?100:Mode==AfcSignalMode.CW||Pilot?20:50;
        internal Source(ReplayCase c)
        {
            replay=c;rng=new Random(c.Seed);
            Axis=(c.Seed&1)==0?1:-1;
            Pilot=c.Scenario.Mode=="Pilot";
            Mode=Pilot?AfcSignalMode.SSB:Enum.Parse<AfcSignalMode>(c.Scenario.Mode);
            Onset=Rate*75/1000+rng.Next(Rate*100/1000);
            End=Onset+Rate*c.Scenario.DurationMs/1000;
            Center=Mode==AfcSignalMode.FM?-1800:Pilot?Axis*700:0;
            Offset=(rng.NextDouble()-.5)*c.Scenario.OffsetSpanHz;
            Drift=Mode==AfcSignalMode.SSB&&!Pilot?60:5;
            phase0=rng.NextDouble()*Math.Tau;phase=otherPhase=phase0;
            keyPhase=rng.NextDouble()*.288;
            bool tone=Mode==AfcSignalMode.CW||Pilot;
            amplitude=2*Math.Sqrt((tone?1:Mode==AfcSignalMode.FM?6000:2400)*Math.Pow(10,c.Scenario.Strength/10.0)/Rate);
            noise=c.Speech is { } iq?Math.Sqrt(iq.Average(x=>(double)x*x)*(Rate/2/2400.0)/Math.Pow(10,c.Scenario.Strength/10.0)):1;
        }
        internal double Truth(int index)=>Offset+Drift*Math.Max(0,index-Onset)/Rate;
        internal float Next(int index,double cat)
        {
            double t=Math.Max(0,index-Onset)/(double)Rate;
            double hz=Center+Axis*(Truth(index)-cat),value;
            bool on=replay.Scenario.TargetPresent&&index>=Onset&&index<End;
            if(Mode==AfcSignalMode.FM)hz+=2500*(.6*Math.Cos(Math.Tau*300*t)+.4*Math.Cos(Math.Tau*731*t));
            phase+=Math.Tau*(12000+hz)/Rate;
            if(Mode==AfcSignalMode.CW)
            {
                double key=(t+keyPhase)%.288;
                on=on&&(key<.144||key>=.192&&key<.240);
            }
            if(Mode==AfcSignalMode.SSB&&!Pilot)
            {
                if(replay.Speech is { } iq)
                {
                    int j=Math.Max(0,index-Onset)*2;
                    value=j+1<iq.Length?iq[j]*Math.Cos(phase)-Axis*iq[j+1]*Math.Sin(phase):0;
                }
                else
                {
                    double pitch=115+8*Math.Sin(Math.Tau*.7*t);
                    value=0;
                    for(int k=3;k<=15;k++)value+=amplitude/Math.Sqrt(13)*Math.Cos(phase+Axis*Math.Tau*k*pitch*t+phase0*k);
                }
            }
            else value=amplitude*Math.Cos(phase);
            double other=Mode==AfcSignalMode.FM?3000+1200*Math.Cos(Math.Tau*440*t):Center+Axis*90;
            otherPhase+=Math.Tau*(12000+other-Axis*cat)/Rate;
            double interference=replay.Scenario.InterferenceDb==-100?0:amplitude*Math.Pow(10,replay.Scenario.InterferenceDb/20.0)*Math.Cos(otherPhase);
            double gaussian=Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(Math.Tau*rng.NextDouble());
            return (float)(noise*gaussian+(on?value:0)+interference);
        }
    }

    private sealed class ReplayState
    {
        internal double Actual,Requested;
        internal readonly Queue<(int Due,double Hz)> Commands=new();
        internal double? Presence,Estimate,Software,Request,Applied;
        internal int Samples,Good,Base,HardwareGood,SoftwareSamples,WrongSoftware,Writes,WrongWrites,Post,FalsePresence,FalseCandidates;
        internal double Squared,HardwareSquared,NoAfcSquared,DspMs;
        internal readonly List<(int Sample,long Hz)> CatTrace=new();
        internal Result Result()=>new(Presence,Estimate,Software,Request,Applied,Samples,Good,Base,HardwareGood,SoftwareSamples,WrongSoftware,
            Writes,WrongWrites,Post,FalsePresence,FalseCandidates,Squared,HardwareSquared,NoAfcSquared,DspMs,
            string.Join(";",CatTrace.Select(x=>$"{x.Sample}:{x.Hz}")));
    }

    private static Result Replay(ReplayCase c,AfcAcquisitionPreset? preset)
    {
        var source=new Source(c);
        var dsp=new AfcSignalProcessing();
        var ctrl=new AfcController();
        ctrl.Configure(source.Mode,AfcControlMode.Auto);
        if(source.Mode==AfcSignalMode.SSB&&!source.Pilot)ctrl.LockHere();else ctrl.CenterOn(source.Center);
        var timeline=new AfcCatTimeline();
        var hints=new AfcTrackingHintTimeline();
        var state=new ReplayState();
        var profile=preset is { } strategy?AfcTrackingProfile.ForProduction(source.Mode,source.Pilot,strategy):
            AfcTrackingProfile.For(source.Mode,source.Pilot,AfcAcquisitionPreset.Adaptive);
        int blocks=(source.End+Rate/2+Block-1)/Block;
        var pcm=new float[blocks*Block];
        int lastAnalysis=-100000;
        for(int b=0;b<blocks;b++)
        {
            while(state.Commands.Count>0&&state.Commands.Peek().Due<=b)state.Actual=state.Commands.Dequeue().Hz;
            int start=b*Block,finish=start+Block;
            DateTime utc=Epoch.AddSeconds(start/(double)Rate),end=Epoch.AddSeconds(finish/(double)Rate);
            timeline.RecordReadback((long)(Nominal+state.Actual),utc);
            hints.Record(new(utc,ctrl.PredictIfAt(utc,Nominal+state.Actual,Nominal),-source.Axis*state.Actual));
            var tuning=ctrl.SoftwareIfTuningAt(utc,Nominal+state.Actual,Nominal,0,false);
            MeasureBlock(c,source,state,tuning,start,finish);
            for(int i=start;i<finish;i++)pcm[i]=source.Next(i,state.Actual);
            int count=Math.Min(finish,profile.WindowSamples);
            if(count<profile.MinimumSamples||finish-lastAnalysis<profile.CadenceMilliseconds*Rate/1000)continue;
            lastAnalysis=finish;
            long stamp=Stopwatch.GetTimestamp();
            var frame=pcm.AsSpan(finish-count,count);
            var center=end.AddSeconds(-count/(2.0*Rate));
            double prediction=ctrl.PredictIfAt(end,Nominal+state.Actual,Nominal);
            var obs=preset is { } selected
                ?dsp.AnalyzeProduction(frame,new(source.Mode,center,1,source.Center,source.Pilot,selected,
                    finish,prediction,-source.Axis*state.Actual,hints))
                :dsp.Analyze(frame,source.Mode,center,1,source.Center,source.Pilot,AfcAcquisitionPreset.Adaptive,
                    endSample:finish,predictedIfHz:prediction,receiverCoordinateHz:-source.Axis*state.Actual,trackingTimeline:hints);
            state.DspMs+=Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            bool aligned=timeline.TryWindowReadback(obs.SampleUtc,obs.WindowSeconds,out long cat,out double uncertainty);
            EvaluateObservation(c,source,state,obs,(finish,aligned,cat),timeline);
            ctrl.Observe(obs,new AfcObservationContext(cat,source.Axis,2000,20,2,false,CatReadbackIsTimeAligned:aligned,
                UseRfResidual:true,ModelRfHz:Nominal,CatUncertaintyHz:uncertainty,AllowSsbRelative:!source.Pilot&&source.Mode==AfcSignalMode.SSB));
            if(obs.BurstKind!=AfcBurstKind.None)continue;
            ctrl.Tick(end);
            double target=Math.Round(ctrl.GetRxCorrectionAt(end,timeline.EstimatedLatencySeconds,false));
            if(target==state.Requested)continue;
            RecordCommand(c,source,state,target,finish);
            timeline.RecordRequest((long)(Nominal+target),end,AfcCatWriteSource.Afc);
            int delay=(int)Math.Ceiling(c.Scenario.LatencyMs/25.0);
            state.Commands.Enqueue((b+1+delay,target));
        }
        return state.Result();
    }

    private static void MeasureBlock(ReplayCase c,Source source,ReplayState state,AfcSoftwareIfTuning? tuning,int start,int finish)
    {
        int lo=Math.Max(start,source.Onset),hi=Math.Min(finish,source.End);
        if(!c.Scenario.TargetPresent)
        {
            if(tuning.HasValue&&Math.Abs(tuning.Value.OffsetHz)>1)state.WrongSoftware+=finish-start;
            return;
        }
        if(hi<=lo)return;
        int count=hi-lo;
        double truth=source.Truth((lo+hi)/2);
        double hardware=truth-state.Actual;
        DateTime midpoint=Epoch.AddSeconds((lo+hi)/(2.0*Rate));
        if(tuning is { } pending&&pending.ValidUntilUtc!=default&&midpoint>=pending.ValidUntilUtc)tuning=null;
        double combined=hardware-source.Axis*(tuning?.At(midpoint)??0);
        state.Samples+=count;state.Squared+=combined*combined*count;state.HardwareSquared+=hardware*hardware*count;state.NoAfcSquared+=truth*truth*count;
        if(Math.Abs(truth)<=source.Tolerance)state.Base+=count;
        if(Math.Abs(hardware)<=source.Tolerance)
        {
            state.HardwareGood+=count;
            if(state.Writes>0&&state.Actual!=0)state.Applied??=(lo-source.Onset)*1000.0/Rate;
        }
        if(Math.Abs(combined)<=source.Tolerance)state.Good+=count;
        if(tuning.HasValue)
        {
            state.SoftwareSamples+=count;
            if(Math.Abs(combined)<=source.Tolerance)state.Software??=(lo-source.Onset)*1000.0/Rate;
            else state.WrongSoftware+=count;
        }
    }

    private static void EvaluateObservation(ReplayCase c,Source source,ReplayState state,AfcObservation obs,
        (int Finish,bool Aligned,long Cat) at,AfcCatTimeline timeline)
    {
        bool detected=obs.BurstKind is not (AfcBurstKind.None or AfcBurstKind.NoSignal)||obs.HasAbsoluteReference||obs.HasRelativeReference;
        bool candidate=obs.BurstKind is AfcBurstKind.AbsoluteCandidate or AfcBurstKind.RelativeCandidate||
            (obs.HasAbsoluteReference||obs.HasRelativeReference)&&!obs.Ambiguous;
        if(!c.Scenario.TargetPresent){if(detected)state.FalsePresence++;if(candidate)state.FalseCandidates++;return;}
        if(at.Finish<source.Onset||at.Finish>=source.End)return;
        double delay=(at.Finish-source.Onset)*1000.0/Rate;
        if(detected)state.Presence??=delay;
        if(!candidate||!at.Aligned)return;
        int sample=(int)((obs.SampleUtc-Epoch).TotalSeconds*Rate);
        double expected=source.Axis*(source.Truth(sample)-(at.Cat-Nominal))+source.Center;
        if(obs.BurstKind==AfcBurstKind.RelativeCandidate||obs.HasRelativeReference)
        {
            if(!timeline.TryReadbackAt(obs.RelativeReferenceUtc,out long previous))return;
            int prior=(int)((obs.RelativeReferenceUtc-Epoch).TotalSeconds*Rate);
            expected=source.Axis*(source.Truth(sample)-source.Truth(prior)-(at.Cat-previous));
        }
        if(Math.Abs(obs.IfOffsetHz-expected)<=source.Tolerance)state.Estimate??=delay;
    }

    private static void RecordCommand(ReplayCase c,Source source,ReplayState state,double target,int finish)
    {
        state.Writes++;state.Requested=target;
        state.CatTrace.Add((finish,(long)target));
        if(finish>=source.End)state.Post++;
        int arrival=finish+(int)Math.Ceiling(c.Scenario.LatencyMs/25.0)*Block;
        if(!c.Scenario.TargetPresent||Math.Abs(target-source.Truth(arrival))>source.Tolerance)state.WrongWrites++;
        else if(finish>=source.Onset&&finish<source.End)state.Request??=(finish-source.Onset)*1000.0/Rate;
    }
}
