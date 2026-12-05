using System.Text.Json;
using System.Diagnostics;
using SkyRoof.AFC;

internal static class ModeMatrix
{
    private const int Rate=48000;
    private static readonly DateTime Epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private const int Trials=12;
    private sealed record Case(string Mode,int Strength,int Deviation,int InterferenceDb,int Drift,int CatLatencyMs,bool CleanLeadIn=false,int InitialOffsetSpanHz=60,double FrameStartSeconds=.5,bool TargetPresent=true,bool KnownSpectrumAxis=false);
    private sealed record Result(double? FirstMs,double? LockMs,double? AppliedMs,double? ReacquiredMs,
        bool WrongLock,int Writes,double SumSquared,int ErrorCount,double DspMs,int Measurements,
        int WrongLockedWindows,int AppliedWithinToleranceWindows,int AppliedErrorWindows,double AppliedSquaredError,
        int QualifiedObservations,int WrongQualifiedObservations,int NoAfcWithinToleranceWindows,double NoAfcSquaredError,
        int StableCatObservations,int WrongStableCatObservations,int LockedWrites,int WrongArrivalWrites,double ArrivalSquaredError);
    private static double Gaussian(Random r)=>Math.Sqrt(-2*Math.Log(1-r.NextDouble()))*Math.Cos(2*Math.PI*r.NextDouble());

    public static string Run()
    {
        var groups=new List<object>();
        foreach(int strength in new[]{-5,5,15,25})
        foreach(int deviation in new[]{1500,2500,5000})
        foreach(int interference in new[]{-100,10})
            groups.Add(Evaluate(new("FM",strength,deviation,interference,5,250)));
        foreach(int strength in new[]{-20,-15,-10,-5,0,10})
        foreach(int drift in new[]{0,10,20})
        foreach(int interference in new[]{-100,6})
            groups.Add(Evaluate(new("FT4",strength,0,interference,drift,250)));
        foreach(int strength in new[]{20,30,40})
        foreach(int separation in new[]{25,50,100})
        foreach(int interference in new[]{0,10})
        {
            groups.Add(Evaluate(new("CW",strength,separation,interference,5,250)));
            groups.Add(Evaluate(new("CW",strength,separation,interference,5,250,true)));
        }
        var fmStress=new List<object>();
        foreach(int strength in new[]{-5,5,15,25})
        foreach(int deviation in new[]{1500,5000})
        foreach(int interference in new[]{-100,10})
            fmStress.Add(Evaluate(new("FM",strength,deviation,interference,5,250,InitialOffsetSpanHz:1000)));
        return JsonSerializer.Serialize(new
        {
            Seed=20261204,TrialsPerGroup=Trials,
            Definitions="FM SNR in 6 kHz, FT4 SNR in 2.5 kHz, CW C/N0 dB-Hz. FM truth tolerance 100 Hz, FT4 5 Hz, CW 10 Hz. Correct lock and applied time conditional on success. WrongLock is any locked command outside tolerance; RMSE includes all locked commands. FT4 uses Gaussian-shaped protocol-like simulated symbols, not native messages or CRC. Applied metrics use actual CAT readback over every evaluated window, including acquisition, hold and loss; locked window duty is reported separately. NoAfc metrics are the unchanged nominal tune counterfactual. FmOffsetStress uses independent reporting with initial residual uniformly +/-500Hz, original Groups unchanged. Diagnostic traces retain observations and command transitions for selected deterministic FT4 trials. StableCatObservations additionally excludes CW/FT4 observations above the existing CAT uncertainty gate (FM has no such gate); this is not a controller acceptance count. ArrivalRmseHz and WrongArrivalWrites evaluate newly requested Locked-state commands at scheduled application epoch, separately from original now-epoch WrongLock and actual CAT RMSE.",
            Groups=groups,FmOffsetStress=fmStress,Ft4DiagnosticTraces=TraceFt4(),
            Ft4TimingLatencyStress=Ft4TimingLatencyStress(),AbsentTarget=AbsentTargetStress(),
            Ft4KnownAxis=Ft4KnownAxisStress(),Ft4AbsentTraces=TraceAbsentFt4()
        },new JsonSerializerOptions{WriteIndented=true});
    }

    // Separate one-factor stress suites; original matrix, seeds and
    // historical metrics are unchanged. Absent target means any lock
    // or AFC write is reported, even if accidentally near the nominal IF.
    private static object[] Ft4TimingLatencyStress()
    {
        var groups=new List<object>();
        foreach(int snr in new[]{-10,10})
        foreach(int delay in new[]{0,1000})
        foreach(double start in new[]{-1.0,.1,1.0})
            groups.Add(Evaluate(new("FT4",snr,0,6,20,delay,FrameStartSeconds:start)));
        return groups.ToArray();
    }

    private static object[] AbsentTargetStress()
    {
        var scenarios=new[]{new Case("CW",30,100,-100,0,250,TargetPresent:false),
            new Case("CW",30,100,10,0,250,TargetPresent:false),
            new Case("FM",15,2500,-100,0,250,TargetPresent:false),
            new Case("FM",15,2500,10,0,250,TargetPresent:false),
            new Case("FT4",0,0,-100,0,250,TargetPresent:false),
            new Case("FT4",0,0,6,0,250,TargetPresent:false),
            new Case("FT4",0,0,6,0,250,TargetPresent:false,KnownSpectrumAxis:true)};
        return scenarios.Select(c=>
        {
            var rows=Enumerable.Range(0,Trials).Select(i=>RunTrial(c,20261204+i)).ToArray();
            return (object)new { Scenario=c,Trials=rows.Length,
                FalseLockTrials=rows.Count(x=>x.ErrorCount>0),
                FalseLockedWindows=rows.Sum(x=>x.ErrorCount),FalseCatWrites=rows.Sum(x=>x.Writes),
                Measurements=rows.Sum(x=>x.Measurements) };
        }).ToArray();
    }

    private static object[] Ft4KnownAxisStress()
    {
        var groups=new List<object>();
        foreach(int strength in new[]{-20,-15,-10,-5,0,10})
        foreach(int drift in new[]{0,10,20})
        foreach(int interference in new[]{-100,6})
            groups.Add(Evaluate(new("FT4",strength,0,interference,drift,250,KnownSpectrumAxis:true)));
        return groups.ToArray();
    }

    private static object[] TraceAbsentFt4()
    {
        var output=new List<object>();
        foreach(bool known in new[]{false,true})
        for(int seed=20261204;seed<20261216;seed++)
        {
            var scenario=new Case("FT4",0,0,6,0,250,TargetPresent:false,KnownSpectrumAxis:known);
            var trace=new List<object>();
            var result=RunTrial(scenario,seed,trace);
            output.Add(new { Scenario=scenario,Seed=seed,Result=result,Trace=trace });
        }
        return output.ToArray();
    }

    private static object Evaluate(Case c)
    {
        var rows=Enumerable.Range(0,Trials).Select(i=>RunTrial(c,20261204+i)).ToArray();
        int count=rows.Sum(r=>r.ErrorCount);
        return new { Scenario=c,Trials=rows.Length,FirstObservation=Distribution(rows.Select(r=>r.FirstMs)),
            CorrectLock=Distribution(rows.Select(r=>r.LockMs)),ActualTune=Distribution(rows.Select(r=>r.AppliedMs)),
            Reacquisition=Distribution(rows.Select(r=>r.ReacquiredMs)),WrongLockTrials=rows.Count(r=>r.WrongLock),
            CatWrites=rows.Sum(r=>r.Writes),RmseHz=count==0?(double?)null:Math.Sqrt(rows.Sum(r=>r.SumSquared)/count),
            DspMs=rows.Sum(r=>r.DspMs),Measurements=rows.Sum(r=>r.Measurements),
            LockedWindows=count,WrongLockedWindows=rows.Sum(r=>r.WrongLockedWindows),
            AppliedWithinToleranceWindows=rows.Sum(r=>r.AppliedWithinToleranceWindows),
            AppliedErrorWindows=rows.Sum(r=>r.AppliedErrorWindows),
            AppliedRmseHz=Math.Sqrt(rows.Sum(r=>r.AppliedSquaredError)/Math.Max(1,rows.Sum(r=>r.Measurements))),
            QualifiedObservations=rows.Sum(r=>r.QualifiedObservations),
            WrongQualifiedObservations=rows.Sum(r=>r.WrongQualifiedObservations),
            StableCatObservations=rows.Sum(r=>r.StableCatObservations),
            WrongStableCatObservations=rows.Sum(r=>r.WrongStableCatObservations),
            LockedWrites=rows.Sum(r=>r.LockedWrites),WrongArrivalWrites=rows.Sum(r=>r.WrongArrivalWrites),
            ArrivalRmseHz=rows.Sum(r=>r.LockedWrites)==0?(double?)null:Math.Sqrt(rows.Sum(r=>r.ArrivalSquaredError)/rows.Sum(r=>r.LockedWrites)),
            NoAfcWithinToleranceWindows=rows.Sum(r=>r.NoAfcWithinToleranceWindows),
            NoAfcRmseHz=Math.Sqrt(rows.Sum(r=>r.NoAfcSquaredError)/Math.Max(1,rows.Sum(r=>r.Measurements))) };
    }

    private static object Distribution(IEnumerable<double?> values)
    {
        var v=values.Where(x=>x.HasValue).Select(x=>x.GetValueOrDefault()).Order().ToArray();
        double? Q(double p)=>v.Length==0?null:v[(int)Math.Ceiling(v.Length*p)-1];
        return new { Count=v.Length,P50=Q(.5),P95=Q(.95),P99=Q(.99) };
    }

    private static object[] TraceFt4()
    {
        var cases=new[]{new Case("FT4",10,0,-100,0,250),new Case("FT4",10,0,-100,20,250),
            new Case("FT4",0,0,6,0,250),new Case("FT4",-5,0,6,20,250)};
        return cases.SelectMany(c=>new[]{20261204,20261205}.Select(seed=>
        {
            var trace=new List<object>();
            var result=RunTrial(c,seed,trace);
            return (object)new { Scenario=c,Seed=seed,Result=result,Trace=trace };
        })).ToArray();
    }

    private static Result RunTrial(Case c,int seed,List<object>? trace=null)
    {
        var rng=new Random(seed);
        var mode=Enum.Parse<AfcSignalMode>(c.Mode);
        int sign=(seed&1)==0?1:-1;
        double nominal=145900000,offset=(rng.NextDouble()-.5)*c.InitialOffsetSpanHz;
        double center=mode==AfcSignalMode.FM?-1800:mode==AfcSignalMode.FT4?800:0;
        double tolerance=mode==AfcSignalMode.FM?100:mode==AfcSignalMode.FT4?5:10;
        var profile=AfcTrackingProfile.For(mode,false,AfcAcquisitionPreset.Adaptive);
        int block=Rate*profile.CadenceMilliseconds/1000,blocks=(int)Math.Ceiling((mode==AfcSignalMode.FT4?6:4)*Rate/(double)block);
        var pcm=new float[block*blocks];
        var source=new Waveform(c,sign,center,offset,rng);
        var dsp=new AfcSignalProcessing();
        if(c.KnownSpectrumAxis)dsp.SetFt4SpectrumAxis(sign);
        var ctrl=new AfcController();
        ctrl.Configure(mode,AfcControlMode.Auto);
        ctrl.CenterOn(center);
        var timeline=new AfcCatTimeline();
        var commands=new Queue<(int Due,double Value)>();
        double actual=nominal,requested=nominal,cpu=0,ss=0;
        int writes=0,n=0,measurements=0,wrongWindows=0,appliedGood=0,appliedBad=0;
        double appliedSquared=0,noAfcSquared=0;
        int qualified=0,wrongQualified=0,noAfcGood=0,stable=0,wrongStable=0,lockedWrites=0,wrongArrival=0;
        double arrivalSquared=0;
        double? first=null,locked=null,applied=null,reacquired=null;
        bool wrong=false;
        int delay=(int)Math.Ceiling(c.CatLatencyMs/(double)profile.CadenceMilliseconds);
        for(int b=0;b<blocks;b++)
        {
            while(commands.Count>0&&commands.Peek().Due<=b)actual=commands.Dequeue().Value;
            DateTime start=Epoch.AddSeconds(b*block/(double)Rate),end=start.AddSeconds(block/(double)Rate);
            timeline.RecordReadback((long)actual,start);
            for(int j=0;j<block;j++)
            {
                int index=b*block+j;
                pcm[index]=source.Next(index,actual-nominal);
            }
            int endSample=(b+1)*block,window=Math.Min(endSample,profile.WindowSamples);
            if(window<profile.MinimumSamples)continue;
            var hint=ctrl.PredictIfAt(end,actual,nominal);
            long stamp=Stopwatch.GetTimestamp();
            var obs=dsp.Analyze(pcm.AsSpan(endSample-window,window),mode,end.AddSeconds(-window/(2.0*Rate)),1,
                center,acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:endSample,predictedIfHz:hint,receiverCoordinateHz:sign*(nominal-actual));
            cpu+=Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;measurements++;
            bool aligned=timeline.TryWindowReadback(obs.SampleUtc,obs.WindowSeconds,out long cat,out double uncertainty);
            double sampleTruth=offset+c.Drift*(obs.SampleUtc-Epoch).TotalSeconds;
            double? observationError=aligned&&obs.HasAbsoluteReference&&!obs.Ambiguous
                ?cat-nominal+sign*(obs.IfOffsetHz-center)-sampleTruth:null;
            if(observationError is { } measured)
            {
                qualified++;
                if(mode==AfcSignalMode.FM||uncertainty<=Math.Max(8,3*obs.SigmaHz))
                {
                    stable++;
                    if(Math.Abs(measured)>tolerance)wrongStable++;
                }
                if(Math.Abs(measured)<=tolerance)first??=(end-Epoch).TotalMilliseconds;
                else wrongQualified++;
            }
            ctrl.Observe(obs,new AfcObservationContext(cat,sign,2000,20,2,false,CatReadbackIsTimeAligned:aligned,
                UseRfResidual:true,ModelRfHz:nominal,CatUncertaintyHz:uncertainty));
            ctrl.Tick(end);
            double truth=offset+c.Drift*(end-Epoch).TotalSeconds;
            double appliedError=actual-nominal-truth;
            appliedSquared+=appliedError*appliedError;
            noAfcSquared+=truth*truth;
            if(Math.Abs(truth)<=tolerance)noAfcGood++;
            if(Math.Abs(appliedError)<=tolerance)appliedGood++;else appliedBad++;
            double target=Math.Round(nominal+ctrl.GetRxCorrectionAt(end,timeline.EstimatedLatencySeconds,false));
            if(ctrl.Snapshot.State==AfcLockState.Locked)
            {
                double e=target-nominal-truth;ss+=e*e;n++;
                if(Math.Abs(e)>tolerance){wrong=true;wrongWindows++;}
                else
                {
                    locked??=(end-Epoch).TotalMilliseconds;
                    if(mode!=AfcSignalMode.FT4&&(end-Epoch).TotalSeconds>=2.5&&obs.HasAbsoluteReference)
                        reacquired??=(end-Epoch).TotalMilliseconds-2500;
                }
            }
            if(locked.HasValue&&Math.Abs(actual-nominal-truth)<=tolerance)applied??=(end-Epoch).TotalMilliseconds;
            if(trace!=null&&(obs.HasAbsoluteReference||obs.Ambiguous||target!=requested))
                trace.Add(new { TimeMs=(end-Epoch).TotalMilliseconds,SampleMs=(obs.SampleUtc-Epoch).TotalMilliseconds,
                    FrameMs=obs.Ft4FrameUtc==default?(double?)null:(obs.Ft4FrameUtc-Epoch).TotalMilliseconds,
                    obs.HasAbsoluteReference,obs.Ambiguous,obs.Confidence,obs.SigmaHz,obs.IfOffsetHz,obs.Ft4Axis,obs.TargetTrackId,
                    ObservationErrorHz=observationError,CatAligned=aligned,CatUncertaintyHz=double.IsFinite(uncertainty)?uncertainty:(double?)null,
                    State=ctrl.Snapshot.State.ToString(),Stage=ctrl.Snapshot.Stage.ToString(),
                    TrueResidualHz=truth,CommandResidualHz=target-nominal,AppliedResidualHz=actual-nominal });
            if(target!=requested)
            {
                if(ctrl.Snapshot.State==AfcLockState.Locked)
                {
                    // The simulator applies this command at the start of
                    // block b+1+delay. Keep the old now-epoch metric too.
                    double error=target-nominal-(truth+c.Drift*delay*block/Rate);
                    lockedWrites++;arrivalSquared+=error*error;
                    if(Math.Abs(error)>tolerance)wrongArrival++;
                }
                requested=target;writes++;timeline.RecordRequest((long)target,end,AfcCatWriteSource.Afc);
                commands.Enqueue((b+1+delay,target));
            }
        }
        return new(first,locked,applied,reacquired,wrong,writes,ss,n,cpu,measurements,
            wrongWindows,appliedGood,appliedBad,appliedSquared,qualified,wrongQualified,noAfcGood,noAfcSquared,
            stable,wrongStable,lockedWrites,wrongArrival,arrivalSquared);
    }

    private sealed class Waveform
    {
        private readonly Case config;
        private readonly Random rng;
        private readonly int sign;
        private readonly double center,offset,amplitude,neighbor;
        private readonly double[] tones;
        private double phase,otherPhase;
        internal Waveform(Case c,int sign,double center,double offset,Random rng)
        {
            config=c;this.sign=sign;this.center=center;this.offset=offset;this.rng=rng;
            double bw=c.Mode=="FM"?6000:c.Mode=="FT4"?2500:1;
            amplitude=2*Math.Sqrt(bw*Math.Pow(10,c.Strength/10.0)/Rate);
            neighbor=c.InterferenceDb==-100?0:amplitude*Math.Pow(10,c.InterferenceDb/20.0);
            tones=Enumerable.Range(0,105).Select(_=>(double)rng.Next(4)).ToArray();
            int[][] sync={new[]{0,1,3,2},new[]{1,0,2,3},new[]{2,3,1,0},new[]{3,2,0,1}};
            for(int g=0;g<4;g++)for(int j=0;j<4;j++)tones[1+33*g+j]=sync[g][j];
        }

        internal float Next(int index,double cat)
        {
            double t=index/(double)Rate;
            double f=center+sign*(offset+config.Drift*t-cat),other;
            bool on=t>=.1&&(t<1.5||t>=2.5);
            if(config.Mode=="FM")
            {
                f+=config.Deviation*(.6*Math.Cos(2*Math.PI*300*t)+.4*Math.Cos(2*Math.PI*700*t));
                other=3000+sign*(-cat)+1200*Math.Cos(2*Math.PI*440*t);
            }
            else if(config.Mode=="FT4")
            {
                double symbol=(t-config.FrameStartSeconds)/.048;
                on=symbol>=0&&symbol<tones.Length;
                f+=sign*SmoothTone(symbol)/.048;
                other=center+120+sign*(-cat)+sign*SmoothTone(symbol+1)/.048;
            }
            else
            {
                double key=(t-.1)%(.048*10);
                on=on&&(key<.144||(key>=.192&&key<.240)||(key>=.288&&key<.432));
                // The interfering tone moves independently across the chosen lane.
                other=center+sign*(offset+config.Deviation-2*config.Deviation*t/4-cat);
            }
            phase+=2*Math.PI*(12000+f)/Rate;
            otherPhase+=2*Math.PI*(12000+other)/Rate;
            double interferer=config.CleanLeadIn&&t<.8?0:neighbor;
            return (float)(Gaussian(rng)+(on&&config.TargetPresent?amplitude*Math.Cos(phase):0)+interferer*Math.Cos(otherPhase));
        }

        private double SmoothTone(double symbol)
        {
            // Gaussian approximation of GFSK, BT about 1.0. This is a
            // sync stress waveform, not a protocol encoder.
            int mid=(int)Math.Floor(symbol);
            double sum=0,w=0;
            for(int j=mid-1;j<=mid+1;j++)
            {
                double d=(symbol-j-.5)/.28,weight=Math.Exp(-.5*d*d);
                sum+=tones[Math.Clamp(j,0,tones.Length-1)]*weight;w+=weight;
            }
            return sum/Math.Max(w,1e-12);
        }
    }
}
