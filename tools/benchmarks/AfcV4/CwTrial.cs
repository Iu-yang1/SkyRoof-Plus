using System.Diagnostics;
using SkyRoof.AFC;

internal sealed record CwTrial(double? FirstMs,double? LockMs,double? AppliedMs,
    double? ReacquireMs,bool WrongLock,int Writes,double SumSquared,int ErrorCount,double ProcessingMs,double AllLockedSquared,int AllLockedCount,
    double HardwareSquared,double CombinedSquared,int ReplayWindows,int SoftwareWindows)
{
    private const int Rate=48000, Block=2400;
    private static readonly DateTime Epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private static double Gaussian(Random random) =>
        Math.Sqrt(-2*Math.Log(1-random.NextDouble()))*Math.Cos(2*Math.PI*random.NextDouble());

    internal static CwTrial Run(int seed,int? cn0,int wpm,int latency,int sign)
    {
        var rng=new Random(seed);
        var dsp=new AfcSignalProcessing();
        var controller=new AfcController();
        var timeline=new AfcCatTimeline();
        var hints=new AfcTrackingHintTimeline();
        controller.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        controller.CenterOn(0);
        const double nominal=145900000;
        double truth=(rng.NextDouble()-.5)*80;
        double amplitude=cn0 is int c?2*Math.Sqrt(Math.Pow(10,c/10.0)/Rate):0;
        double phase=rng.NextDouble()*2*Math.PI, actual=nominal, requested=actual;
        var commands=new Queue<(int Block,double Target)>();
        double? first=null,locked=null,applied=null,reacquired=null;
        bool wrong=false;
        double squared=0,cpu=0,allLockedSquared=0;
        int allLockedCount=0;
        double hardwareSquared=0,combinedSquared=0;
        int replayWindows=0,softwareWindows=0;
        int errors=0,writes=0;
        int delay=(int)Math.Ceiling(latency/50.0);
        int blocks=cn0.HasValue?100:40;
        var pcm=new float[blocks*Block];
        // Leave the carrier off from 1.5 to 2.5 seconds for a recovery test.
        for(int b=0;b<blocks;b++)
        {
            while(commands.Count>0&&commands.Peek().Block<=b)actual=commands.Dequeue().Target;
            DateTime start=Epoch.AddMilliseconds(b*50);
            timeline.RecordReadback((long)actual,start);
            hints.Record(new(start,controller.PredictIfAt(start,actual,nominal),sign*(nominal-actual)));
            // Evaluate the software branch before observing this block:
            // no use of the current block or future CAT readback.
            var tuning=controller.SoftwareIfTuningAt(start,actual,nominal,0,false);
            if(cn0.HasValue&&b>=2)
            {
                double raw=sign*(truth-(actual-nominal));
                double remaining=tuning?.At(start.AddMilliseconds(25))??0;
                hardwareSquared+=raw*raw;combinedSquared+=(raw-remaining)*(raw-remaining);
                replayWindows++;if(tuning.HasValue)softwareWindows++;
            }
            for(int j=0;j<Block;j++)
            {
                int i=b*Block+j;
                double t=i/(double)Rate;
                double d=wpm>0?1.2/wpm:0;
                double k=wpm>0?(t-.1)%(10*d):0;
                bool on=t>=.1&&(t<1.5||t>=2.5)&&(wpm==0||k<3*d||(k>=4*d&&k<5*d)||(k>=6*d&&k<9*d));
                phase+=2*Math.PI*(12000+sign*(truth-(actual-nominal)))/Rate;
                pcm[i]=(float)(Gaussian(rng)+(on?amplitude*Math.Cos(phase):0));
            }
            int end=(b+1)*Block,count=Math.Min(end,AfcTrackingProfile.For(AfcSignalMode.CW,false,AfcAcquisitionPreset.Adaptive).WindowSamples);
            DateTime endUtc=start.AddMilliseconds(50);
            double hint=controller.PredictIfAt(endUtc,actual,nominal);
            long stamp=Stopwatch.GetTimestamp();
            var obs=dsp.Analyze(pcm.AsSpan(end-count,count),AfcSignalMode.CW,
                endUtc.AddSeconds(-count/(2.0*Rate)),1,0,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
                endSample:end,predictedIfHz:hint,receiverCoordinateHz:sign*(nominal-actual),trackingTimeline:hints);
            cpu+=Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            bool aligned=timeline.TryWindowReadback(obs.SampleUtc,obs.WindowSeconds,out long rf,out double uncertainty);
            double measured=rf-nominal+sign*obs.IfOffsetHz;
            if(aligned&&obs.HasAbsoluteReference&&Math.Abs(measured-truth)<=10&&b>=2)
                first??=(b+1)*50-100;
            controller.Observe(obs,new AfcObservationContext(rf,sign,2000,20,1,false,
                CatReadbackIsTimeAligned:aligned,UseRfResidual:true,ModelRfHz:nominal,CatUncertaintyHz:uncertainty));
            controller.Tick(endUtc);
            var snap=controller.Snapshot;
            double target=Math.Round(nominal+controller.GetRxCorrectionAt(endUtc,timeline.EstimatedLatencySeconds,false));
            if(snap.State==AfcLockState.Locked)
            {
                double error=target-nominal-truth;
                if(cn0.HasValue){allLockedSquared+=error*error;allLockedCount++;}
                if(!cn0.HasValue||b<2||Math.Abs(error)>10)wrong=true;
                else
                {
                    locked??=(b+1)*50-100;
                    if(b>=50&&obs.HasAbsoluteReference)reacquired??=(b+1)*50-2500;
                    squared+=error*error;errors++;
                }
            }
            if(locked.HasValue&&Math.Abs(actual-nominal-truth)<=10)applied??=(b+1)*50-100;
            if(target!=requested)
            {
                requested=target;writes++;
                timeline.RecordRequest((long)target,endUtc,AfcCatWriteSource.Afc);
                commands.Enqueue((b+1+delay,target));
            }
        }
        return new(first,locked,applied,reacquired,wrong,writes,squared,errors,cpu,allLockedSquared,allLockedCount,
            hardwareSquared,combinedSquared,replayWindows,softwareWindows);
    }

    internal static object Summarize(int cn0,int wpm,int latency,CwTrial[] group)
    {
        static object Distribution(IEnumerable<double?> values)
        {
            var a=values.Where(v=>v.HasValue).Select(v=>v!.Value).Order().ToArray();
            double? Q(double p)=>a.Length==0?null:a[(int)Math.Ceiling(a.Length*p)-1];
            return new { Count=a.Length,P50=Q(.5),P95=Q(.95),P99=Q(.99) };
        }
        int n=group.Sum(x=>x.ErrorCount);
        return new { Cn0=cn0,Wpm=wpm,CatLatencyMs=latency,Trials=group.Length,
            FirstObservationMs=Distribution(group.Select(x=>x.FirstMs)),
            CorrectLockMs=Distribution(group.Select(x=>x.LockMs)),
            ActualTunedMs=Distribution(group.Select(x=>x.AppliedMs)),
            ReacquireMs=Distribution(group.Select(x=>x.ReacquireMs)),
            WrongLockTrials=group.Count(x=>x.WrongLock),CatWrites=group.Sum(x=>x.Writes),
            RmseHz=n>0?Math.Sqrt(group.Sum(x=>x.SumSquared)/n):(double?)null,
            AllLockedRmseHz=group.Sum(x=>x.AllLockedCount)>0?Math.Sqrt(group.Sum(x=>x.AllLockedSquared)/group.Sum(x=>x.AllLockedCount)):(double?)null,
            DspProcessingMs=group.Sum(x=>x.ProcessingMs),
            SoftwareReplayWindows=group.Sum(x=>x.ReplayWindows),
            SoftwareActiveWindows=group.Sum(x=>x.SoftwareWindows),
            HardwareOnlyRmseHz=group.Sum(x=>x.ReplayWindows)>0?Math.Sqrt(group.Sum(x=>x.HardwareSquared)/group.Sum(x=>x.ReplayWindows)):(double?)null,
            HardwareAndNcoRmseHz=group.Sum(x=>x.ReplayWindows)>0?Math.Sqrt(group.Sum(x=>x.CombinedSquared)/group.Sum(x=>x.ReplayWindows)):(double?)null };
    }
}
