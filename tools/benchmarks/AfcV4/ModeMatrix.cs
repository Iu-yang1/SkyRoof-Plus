using System.Text.Json;
using System.Diagnostics;
using SkyRoof.AFC;

internal static class ModeMatrix
{
    private const int Rate=48000;
    private static readonly DateTime Epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private const int Trials=12;
    private sealed record Case(string Mode,int Strength,int Deviation,int InterferenceDb,int Drift,int CatLatencyMs,bool CleanLeadIn=false,int InitialOffsetSpanHz=60,bool TargetPresent=true);
    private sealed record Result(double? FirstMs,double? LockMs,double? AppliedMs,double? ReacquiredMs,
        bool WrongLock,int Writes,double SumSquared,int ErrorCount,double DspMs,int Measurements,
        int WrongLockedWindows,int AppliedWithinToleranceWindows,int AppliedErrorWindows,double AppliedSquaredError,
        int QualifiedObservations,int WrongQualifiedObservations,int NoAfcWithinToleranceWindows,double NoAfcSquaredError,
        int StableCatObservations,int WrongStableCatObservations,int LockedWrites,int WrongArrivalWrites,double ArrivalSquaredError);
    private static double Gaussian(Random r)=>Math.Sqrt(-2*Math.Log(1-r.NextDouble()))*Math.Cos(2*Math.PI*r.NextDouble());

    public static string Run(bool reuse=false)
    {
        var groups=new List<object>();
        foreach(int strength in new[]{-5,5,15,25})
        foreach(int deviation in new[]{1500,2500,5000})
        foreach(int interference in new[]{-100,10})
            groups.Add(Evaluate(new("FM",strength,deviation,interference,5,250),reuse));
        foreach(int strength in new[]{20,30,40})
        foreach(int separation in new[]{25,50,100})
        foreach(int interference in new[]{0,10})
        {
            groups.Add(Evaluate(new("CW",strength,separation,interference,5,250),reuse));
            groups.Add(Evaluate(new("CW",strength,separation,interference,5,250,true),reuse));
        }
        var fmStress=new List<object>();
        foreach(int strength in new[]{-5,5,15,25})
        foreach(int deviation in new[]{1500,5000})
        foreach(int interference in new[]{-100,10})
            fmStress.Add(Evaluate(new("FM",strength,deviation,interference,5,250,InitialOffsetSpanHz:1000),reuse));
        return JsonSerializer.Serialize(new
        {
            Seed=20261204,TrialsPerGroup=Trials,Variant=reuse?"CwEnvelope+FmMultiscale":"Production",
            Definitions="FM SNR in 6 kHz, CW C/N0 dB-Hz. FM truth tolerance 100 Hz, CW 10 Hz. Correct lock and applied time conditional on success. FirstObservation retains elapsed simulation time; FirstObservationFromTargetOnset subtracts the original 100 ms lead-in (not the later clean-neighbor lead-in). WrongLock is any locked command outside tolerance; RMSE includes all locked commands. Applied metrics use actual CAT readback over every evaluated window, including acquisition, hold and loss; locked window duty is reported separately. NoAfc metrics are the unchanged nominal tune counterfactual. FmOffsetStress uses independent reporting with initial residual uniformly +/-500Hz, original FM/CW Groups unchanged. StableCatObservations excludes CW observations above the existing CAT uncertainty gate (FM has no such gate); this is not a controller acceptance count. ArrivalRmseHz and WrongArrivalWrites evaluate newly requested Locked-state commands at scheduled application epoch, separately from original now-epoch WrongLock and actual CAT RMSE. FT4 multi-signal decoding and TX own-echo calibration are covered by their independent regression suites; no digital single-target RX servo.",
            Groups=groups,FmOffsetStress=fmStress,AbsentTarget=AbsentTargetStress(reuse)
        },new JsonSerializerOptions{WriteIndented=true});
    }

    // Separate one-factor stress suites; original matrix, seeds and
    // historical metrics are unchanged. Absent target means any lock
    // or AFC write is reported, even if accidentally near the nominal IF.
    private static object[] AbsentTargetStress(bool reuse)
    {
        var scenarios=new[]{new Case("CW",30,100,-100,0,250,TargetPresent:false),
            new Case("CW",30,100,10,0,250,TargetPresent:false),
            new Case("FM",15,2500,-100,0,250,TargetPresent:false),
            new Case("FM",15,2500,10,0,250,TargetPresent:false)};
        return scenarios.Select(c=>
        {
            var rows=Enumerable.Range(0,Trials).Select(i=>RunTrial(c,20261204+i,reuse)).ToArray();
            return (object)new { Scenario=c,Trials=rows.Length,
                FalseLockTrials=rows.Count(x=>x.ErrorCount>0),
                FalseLockedWindows=rows.Sum(x=>x.ErrorCount),FalseCatWrites=rows.Sum(x=>x.Writes),
                Measurements=rows.Sum(x=>x.Measurements) };
        }).ToArray();
    }

    private static object Evaluate(Case c,bool reuse)
    {
        var rows=Enumerable.Range(0,Trials).Select(i=>RunTrial(c,20261204+i,reuse)).ToArray();
        int count=rows.Sum(r=>r.ErrorCount);
        return new { Scenario=c,Trials=rows.Length,FirstObservation=Distribution(rows.Select(r=>r.FirstMs)),
            FirstObservationFromTargetOnset=Distribution(rows.Select(r=>r.FirstMs is double ms
                ? (double?)Math.Max(0,ms-.1*1000):null)),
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

    private static Result RunTrial(Case c,int seed,bool reuse)
    {
        var rng=new Random(seed);
        var mode=Enum.Parse<AfcSignalMode>(c.Mode);
        int sign=(seed&1)==0?1:-1;
        double nominal=145900000,offset=(rng.NextDouble()-.5)*c.InitialOffsetSpanHz;
        double center=mode==AfcSignalMode.FM?-1800:0;
        double tolerance=mode==AfcSignalMode.FM?100:10;
        var profile=AfcTrackingProfile.For(mode,false,AfcAcquisitionPreset.Adaptive);
        int block=Rate*profile.CadenceMilliseconds/1000,blocks=(int)Math.Ceiling(4*Rate/(double)block);
        var pcm=new float[block*blocks];
        var source=new Waveform(c,sign,center,offset,rng);
        var dsp=new AfcSignalProcessing(cwEnvelopeAssociation:reuse,fmMultiscale:reuse);
        var ctrl=new AfcController();
        ctrl.Configure(mode,AfcControlMode.Auto);
        ctrl.CenterOn(center);
        var timeline=new AfcCatTimeline();
        var hints=new AfcTrackingHintTimeline();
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
            hints.Record(new(start,ctrl.PredictIfAt(start,actual,nominal),sign*(nominal-actual)));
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
                center,acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:endSample,predictedIfHz:hint,receiverCoordinateHz:sign*(nominal-actual),trackingTimeline:hints);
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
                    if((end-Epoch).TotalSeconds>=2.5&&obs.HasAbsoluteReference)
                        reacquired??=(end-Epoch).TotalMilliseconds-2500;
                }
            }
            if(locked.HasValue&&Math.Abs(actual-nominal-truth)<=tolerance)applied??=(end-Epoch).TotalMilliseconds;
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
        private double phase,otherPhase;
        internal Waveform(Case c,int sign,double center,double offset,Random rng)
        {
            config=c;this.sign=sign;this.center=center;this.offset=offset;this.rng=rng;
            double bw=c.Mode=="FM"?6000:1;
            amplitude=2*Math.Sqrt(bw*Math.Pow(10,c.Strength/10.0)/Rate);
            neighbor=c.InterferenceDb==-100?0:amplitude*Math.Pow(10,c.InterferenceDb/20.0);
            // Preserve the original noise sequence for historical CW/FM
            // comparison; the removed FT4 simulator consumed these draws.
            for(int i=0;i<105;i++)rng.Next(4);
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

    }
}
