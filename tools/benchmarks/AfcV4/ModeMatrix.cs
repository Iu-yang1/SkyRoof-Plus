using System.Text.Json;
using System.Diagnostics;
using SkyRoof.AFC;

internal static class ModeMatrix
{
    private const int Rate=48000;
    private static readonly DateTime Epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private const int Trials=12;
    private sealed record Case(string Mode,int Strength,int Deviation,int InterferenceDb,int Drift,int CatLatencyMs,bool CleanLeadIn=false);
    private sealed record Result(double? FirstMs,double? LockMs,double? AppliedMs,double? ReacquiredMs,
        bool WrongLock,int Writes,double SumSquared,int ErrorCount,double DspMs,int Measurements,
        int WrongLockedWindows,int AppliedWithinToleranceWindows,int AppliedErrorWindows,double AppliedSquaredError);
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
        return JsonSerializer.Serialize(new
        {
            Seed=20261204,TrialsPerGroup=Trials,
            Definitions="FM SNR in 6 kHz, FT4 SNR in 2.5 kHz, CW C/N0 dB-Hz. FM truth tolerance 100 Hz, FT4 5 Hz, CW 10 Hz. Correct lock and applied time conditional on success. WrongLock is any locked command outside tolerance; RMSE includes all locked commands. FT4 uses Gaussian-shaped protocol-like simulated symbols, not native messages or CRC. Applied metrics use actual CAT readback over every evaluated window, including acquisition, hold and loss; locked window duty is reported separately.",
            Groups=groups
        },new JsonSerializerOptions{WriteIndented=true});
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
            AppliedRmseHz=Math.Sqrt(rows.Sum(r=>r.AppliedSquaredError)/Math.Max(1,rows.Sum(r=>r.Measurements))) };
    }

    private static object Distribution(IEnumerable<double?> values)
    {
        var v=values.Where(x=>x.HasValue).Select(x=>x.GetValueOrDefault()).Order().ToArray();
        double? Q(double p)=>v.Length==0?null:v[(int)Math.Ceiling(v.Length*p)-1];
        return new { Count=v.Length,P50=Q(.5),P95=Q(.95),P99=Q(.99) };
    }

    private static Result RunTrial(Case c,int seed)
    {
        var rng=new Random(seed);
        var mode=Enum.Parse<AfcSignalMode>(c.Mode);
        int sign=(seed&1)==0?1:-1;
        double nominal=145900000,offset=(rng.NextDouble()-.5)*60;
        double center=mode==AfcSignalMode.FM?-1800:mode==AfcSignalMode.FT4?800:0;
        double tolerance=mode==AfcSignalMode.FM?100:mode==AfcSignalMode.FT4?5:10;
        var profile=AfcTrackingProfile.For(mode,false,AfcAcquisitionPreset.Adaptive);
        int block=Rate*profile.CadenceMilliseconds/1000,blocks=(int)Math.Ceiling((mode==AfcSignalMode.FT4?6:4)*Rate/(double)block);
        var pcm=new float[block*blocks];
        var source=new Waveform(c,sign,center,offset,rng);
        var dsp=new AfcSignalProcessing();
        var ctrl=new AfcController();
        ctrl.Configure(mode,AfcControlMode.Auto);
        ctrl.CenterOn(center);
        var timeline=new AfcCatTimeline();
        var commands=new Queue<(int Due,double Value)>();
        double actual=nominal,requested=nominal,cpu=0,ss=0;
        int writes=0,n=0,measurements=0,wrongWindows=0,appliedGood=0,appliedBad=0;
        double appliedSquared=0;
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
            if(aligned&&obs.HasAbsoluteReference&&Math.Abs(cat-nominal+sign*(obs.IfOffsetHz-center)-sampleTruth)<=tolerance)
                first??=(end-Epoch).TotalMilliseconds;
            ctrl.Observe(obs,new AfcObservationContext(cat,sign,2000,20,2,false,CatReadbackIsTimeAligned:aligned,
                UseRfResidual:true,ModelRfHz:nominal,CatUncertaintyHz:uncertainty));
            ctrl.Tick(end);
            double truth=offset+c.Drift*(end-Epoch).TotalSeconds;
            double appliedError=actual-nominal-truth;
            appliedSquared+=appliedError*appliedError;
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
            if(target!=requested)
            {
                requested=target;writes++;timeline.RecordRequest((long)target,end,AfcCatWriteSource.Afc);
                commands.Enqueue((b+1+delay,target));
            }
        }
        return new(first,locked,applied,reacquired,wrong,writes,ss,n,cpu,measurements,
            wrongWindows,appliedGood,appliedBad,appliedSquared);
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
                double symbol=(t-.5)/.048;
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
            return (float)(Gaussian(rng)+(on?amplitude*Math.Cos(phase):0)+interferer*Math.Cos(otherPhase));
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
