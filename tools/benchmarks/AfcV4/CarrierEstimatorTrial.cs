using System.Numerics;
using System.Text.Json;
using SkyRoof.AFC;

internal static class CarrierEstimatorTrial
{
    private const int Rate=1000,N=500,PromptLength=20,Trials=48;
    private static double Gaussian(Random r)=>Math.Sqrt(-2*Math.Log(1-r.NextDouble()))*Math.Cos(Math.Tau*r.NextDouble());
    private static Complex Dft(Complex[] input,int bin)
    {
        Complex sum=Complex.Zero,p=Complex.One,step=Complex.FromPolarCoordinates(1,-Math.Tau*bin/input.Length);
        foreach(var x in input){sum+=x*p;p*=step;}
        return sum;
    }
    internal static string Run()
    {
        var groups=new List<object>();
        foreach(int cn0 in new[]{15,20,25,30,35,40})
        foreach(int wpm in new[]{0,25,40})
        foreach(int drift in new[]{0,10})
        {
            var rows=new List<double[]>();
            for(int i=0;i<Trials;i++)rows.Add(Trial(20261205+i,cn0,wpm,drift));
            string[] names={"LogParabolic","QuinnSecond","KayPrompt","FllPllPrompt"};
            var metrics=names.Select((name,k)=>
            {
                var errors=rows.Select(v=>v[k]).Where(double.IsFinite).ToArray();
                return new {Name=name,Trials,Finite=errors.Length,
                    Within10Hz=errors.Count(e=>Math.Abs(e)<=10),
                    RmseHz=errors.Length==0?(double?)null:Math.Sqrt(errors.Average(e=>e*e)),
                    P95AbsHz=errors.Length==0?(double?)null:errors.Select(Math.Abs).Order().ElementAt((int)Math.Ceiling(errors.Length*.95)-1)};
            }).ToArray();
            groups.Add(new{Cn0=cn0,Wpm=wpm,DriftHzPerSecond=drift,Metrics=metrics});
        }
        return JsonSerializer.Serialize(new{
            Definition="Matched 1 kHz complex lane, 500 ms aperture, common random draws; rectangular DFT peak within +/-55 Hz. Quinn and log-parabolic share its bins. Kay/FLL/PLL use common peak and independent 20 ms prompt sums. Truth at aperture midpoint; finite coverage and full error reported. Offline comparison, not an acquisition or CAT safety gate.",
            Seed=20261205,Groups=groups},new JsonSerializerOptions{WriteIndented=true});
    }
    private static double[] Trial(int seed,int cn0,int wpm,int drift)
    {
        var random=new Random(seed);
        double truth=(random.NextDouble()-.5)*80,phase=random.NextDouble()*Math.Tau;
        double amplitude=Math.Sqrt(Math.Pow(10,cn0/10.0)/Rate);
        var x=new Complex[N];
        for(int i=0;i<N;i++)
        {
            double t=i/(double)Rate-.25;
            phase+=Math.Tau*(truth+drift*t)/Rate;
            double dit=wpm==0?1:1.2/wpm;
            double key=i/(double)Rate%(6*dit);
            bool on=wpm==0||key<3*dit||key>=4*dit&&key<5*dit;
            x[i]=new Complex(Gaussian(random),Gaussian(random))/Math.Sqrt(2)
                +(on?Complex.FromPolarCoordinates(amplitude,phase):Complex.Zero);
        }
        int peak=Enumerable.Range(-27,55).MaxBy(k=>Dft(x,k).Magnitude);
        var l=Dft(x,peak-1);var p=Dft(x,peak);var r=Dft(x,peak+1);
        double a=Math.Log(Math.Max(1e-18,l.Magnitude)),b=Math.Log(Math.Max(1e-18,p.Magnitude)),c=Math.Log(Math.Max(1e-18,r.Magnitude));
        double curvature=a-2*b+c;
        double log=curvature< -1e-12?.5*(a-c)/curvature:0;
        double bin=Rate/(double)N,coarse=peak*bin;
        double quinn=AfcCarrierEstimators.QuinnSecond(l,p,r);
        var prompts=new Complex[N/PromptLength];
        for(int i=0;i<N;i++)prompts[i/PromptLength]+=x[i]*Complex.FromPolarCoordinates(1,-Math.Tau*coarse*i/Rate);
        double promptRate=Rate/(double)PromptLength;
        return new[]{(peak+log)*bin-truth,(peak+quinn)*bin-truth,
            coarse+AfcCarrierEstimators.Kay(prompts,promptRate)-truth,
            coarse+AfcCarrierEstimators.FllPll(prompts,promptRate,PromptLength*3)-truth};
    }
}
