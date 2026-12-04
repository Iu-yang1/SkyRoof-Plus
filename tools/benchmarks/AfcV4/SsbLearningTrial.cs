using System.Text.Json;
using SkyRoof.AFC;

// Offline only. Synthetic speaker groups are disjoint across fit, threshold
// selection and evaluation. No model is used in the production controller.
internal static class SsbLearningTrial
{
    private const int Rate = 48000;
    private sealed record Example(int Speaker, double[] X, bool Correct, double Error);
    private enum Variant { Classical, Voiced, Modulo }
    private static readonly DateTime Epoch = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);

    internal static string Run()
    {
        var examples = new List<Example>();
        var voicedExamples=new List<Example>();
        var moduloExamples=new List<Example>();
        int missing = 0;
        for (int speaker = 0; speaker < 30; speaker++)
        for (int trial = 0; trial < 16; trial++)
        {
            Example? example = Observe(speaker, trial);
            if (example is null) missing++;
            else examples.Add(example);
            var voiced=Observe(speaker,trial,Variant.Voiced);
            if(voiced is not null)voicedExamples.Add(voiced);
            var modulo=Observe(speaker,trial,Variant.Modulo);
            if(modulo is not null)moduloExamples.Add(modulo);
        }
        return Evaluate(examples,480,30,18,24,missing,
            "Synthetic harmonic/formant speech-like pairs, not recorded human speech",96,(voicedExamples,moduloExamples));
    }

    public sealed record CorpusPair(int Speaker, string Path, double OffsetHz, double EpochDeltaSeconds);
    internal static string RunCorpus(string manifest)
    {
        var pairs=JsonSerializer.Deserialize<CorpusPair[]>(File.ReadAllText(manifest))
            ?? throw new InvalidDataException("Corpus manifest is empty.");
        var ids=pairs.Select(p=>p.Speaker).Distinct().Order().ToArray();
        if(ids.Length<10)throw new InvalidDataException("Need at least ten distinct speakers.");
        var examples=new List<Example>();
        var voicedExamples=new List<Example>();
        var moduloExamples=new List<Example>();
        string folder=Path.GetDirectoryName(Path.GetFullPath(manifest)) ?? ".";
        foreach(var pair in pairs)
        {
            var bytes=File.ReadAllBytes(Path.Combine(folder,pair.Path));
            if(bytes.Length!=36000*2*sizeof(float))
                throw new InvalidDataException("Invalid 48kHz paired IF length: "+pair.Path);
            var pcm=new float[72000];
            Buffer.BlockCopy(bytes,0,pcm,0,bytes.Length);
            var example=ObservePair(Array.IndexOf(ids,pair.Speaker),pcm[..36000],pcm[36000..],
                pair.OffsetHz,pair.EpochDeltaSeconds);
            if(example is not null)examples.Add(example);
            var voiced=ObservePair(Array.IndexOf(ids,pair.Speaker),pcm[..36000],pcm[36000..],
                pair.OffsetHz,pair.EpochDeltaSeconds,Variant.Voiced);
            if(voiced is not null)voicedExamples.Add(voiced);
            var modulo=ObservePair(Array.IndexOf(ids,pair.Speaker),pcm[..36000],pcm[36000..],
                pair.OffsetHz,pair.EpochDeltaSeconds,Variant.Modulo);
            if(modulo is not null)moduloExamples.Add(modulo);
        }
        int trainEnd=ids.Length*3/5, validationEnd=ids.Length*4/5;
        return Evaluate(examples,pairs.Length,ids.Length,trainEnd,validationEnd,
            pairs.Length-examples.Count,"LibriSpeech dev-clean real speech; synthetic SSB IF and AWGN",
            pairs.Count(p=>Array.IndexOf(ids,p.Speaker)>=validationEnd),(voicedExamples,moduloExamples));
    }

    private static string Evaluate(List<Example> examples,int trials,int speakers,
        int trainEnd,int validationEnd,int missing,string corpus,int testTrials=96,(List<Example> Voiced,List<Example> Modulo)? experiments=null)
    {
        var train = examples.Where(x => x.Speaker < trainEnd).ToArray();
        var validation = examples.Where(x => x.Speaker >= trainEnd && x.Speaker < validationEnd).ToArray();
        var test = examples.Where(x => x.Speaker >= validationEnd).ToArray();
        if(train.Length==0||validation.Length==0||test.Length==0)
            throw new InvalidDataException("No qualified candidates in one or more speaker partitions.");
        var model = new SmallNetwork();
        model.Fit(train);
        double threshold = SelectThreshold(model, validation);
        return JsonSerializer.Serialize(new
        {
            Corpus = corpus,
            TrainSpeakers = trainEnd, ValidationSpeakers = validationEnd-trainEnd, TestSpeakers = speakers-validationEnd,
            Trials = trials, MissingCandidates = missing, TestTrials=testTrials,
            TrainingCandidates = train.Length, ValidationCandidates = validation.Length,
            TestCandidates = test.Length,
            Definition = "Qualified relative observation; correct when frequency error <= 10 Hz",
            Threshold = threshold,
            Classical = Metrics(test, testTrials, x => x.X[0] >= .6 && x.X[1] <= 1),
            Learned = Metrics(test, testTrials, x => model.Predict(x.X) >= threshold),
            VoicedFallback = experiments is { } v?Metrics(v.Voiced.Where(x=>x.Speaker>=validationEnd).ToArray(),testTrials,
                x=>x.X[0]>=.6&&x.X[1]<=1):null,
            ModuloConsensus = experiments is { } m?Metrics(m.Modulo.Where(x=>x.Speaker>=validationEnd).ToArray(),testTrials,
                x=>x.X[0]>=.6&&x.X[1]<=1):null,
            Deployment = "Offline comparison only"
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static Example? Observe(int speaker, int trial,Variant variant=Variant.Classical)
    {
        var voice = new Random(71000 + speaker);
        var random = new Random(83000 + speaker * 100 + trial);
        double pitch = 85 + 180 * voice.NextDouble();
        double formant = 500 + 1800 * voice.NextDouble();
        double offset = 120 * random.NextDouble() - 60;
        double pitchShift = (trial % 4 == 0 ? .05 : .006) * pitch *
            (2 * random.NextDouble() - 1);
        double noise = Math.Pow(10, -(trial % 5 * 8 - 5) / 20.0);
        var first = SpeechLike(pitch, formant, 0, noise, random);
        var next = SpeechLike(pitch + pitchShift, formant + 200 *
            (2 * random.NextDouble() - 1), offset, noise, random);
        return ObservePair(speaker,first,next,offset,.5,variant);
    }

    private static Example? ObservePair(int speaker,float[] first,float[] next,double offset,double epochDelta,Variant variant=Variant.Classical)
    {
        var analyzer=new AfcSignalProcessing(ssbVoicedFallback:variant==Variant.Voiced,
            ssbModuloConsensus:variant==Variant.Modulo);
        analyzer.Analyze(first, AfcSignalMode.SSB, Epoch, 1,
            acquisitionPreset: AfcAcquisitionPreset.Adaptive);
        var observation = analyzer.Analyze(next, AfcSignalMode.SSB,
            Epoch.AddSeconds(epochDelta), 1, acquisitionPreset: AfcAcquisitionPreset.Adaptive);
        if (!observation.HasRelativeReference) return null;
        double error = observation.IfOffsetHz - offset;
        return new(speaker, new[] { observation.Confidence,
            Math.Min(3, observation.SigmaHz / 30),
            Math.Abs(observation.IfOffsetHz) / 150,
            double.IsFinite(observation.StatisticalSigmaHz)
                ? Math.Min(3, observation.StatisticalSigmaHz / 30) : 3,
            double.IsFinite(observation.StatisticalOffsetHz) ? 1.0 : 0.0 },
            Math.Abs(error) <= 10, error);
    }

    private static float[] SpeechLike(double pitch, double formant, double offset,
        double noise, Random random)
    {
        var result = new float[36000];
        var harmonics = Enumerable.Range(1, (int)(2800 / pitch))
            .Where(h => h * pitch >= 250)
            .Select(h => (Frequency: h * pitch, Phase: random.NextDouble() * 2 * Math.PI,
                Amplitude: Math.Exp(-Math.Pow((h * pitch - formant) / 650, 2)) / Math.Sqrt(h)))
            .ToArray();
        double scale = Math.Sqrt(harmonics.Sum(h => h.Amplitude * h.Amplitude) / 2);
        for (int i = 0; i < result.Length; i++)
        {
            double t = i / (double)Rate, value = 0;
            foreach (var h in harmonics)
                value += h.Amplitude * Math.Cos(2 * Math.PI *
                    (12000 + h.Frequency + offset) * t + h.Phase);
            double gaussian = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) *
                Math.Cos(2 * Math.PI * random.NextDouble());
            result[i] = (float)(value / Math.Max(scale, 1e-9) + noise * gaussian);
        }
        return result;
    }

    private static double SelectThreshold(SmallNetwork model, Example[] validation)
    {
        double chosen = 1, best = -1;
        for (int n = 1; n <= 20; n++)
        {
            double threshold = n / 20.0;
            int good = validation.Count(x => x.Correct && model.Predict(x.X) >= threshold);
            int bad = validation.Count(x => !x.Correct && model.Predict(x.X) >= threshold);
            double score = good - 4 * bad;
            if (score >= best) { best = score; chosen = threshold; }
        }
        return chosen;
    }

    private static object Metrics(Example[] examples, int testTrials, Func<Example, bool> accept)
    {
        var selected = examples.Where(accept).ToArray();
        int good = selected.Count(x => x.Correct);
        return new { Candidates = examples.Length, Accepted = selected.Length,
            Correct = good, Incorrect = selected.Length - good,
            TestTrials=testTrials, CorrectCoverage=good/(double)testTrials, FalseAcceptanceRate=(selected.Length-good)/(double)testTrials,
            Precision = selected.Length == 0 ? (double?)null : good / (double)selected.Length,
            RmseHz = selected.Length == 0 ? (double?)null :
                Math.Sqrt(selected.Average(x => x.Error * x.Error)) };
    }

    private sealed class SmallNetwork
    {
        private readonly double[,] w = new double[6, 6];
        private readonly double[] v = new double[7];

        internal SmallNetwork()
        {
            var rng = new Random(92417);
            for (int h = 0; h < 6; h++)
            for (int k = 0; k < 6; k++) w[h, k] = (rng.NextDouble() - .5) * .2;
        }

        private double[] Hidden(double[] x)
        {
            var hidden = new double[6];
            for (int h = 0; h < 6; h++)
            {
                double z = w[h, 5];
                for (int k = 0; k < 5; k++) z += w[h, k] * x[k];
                hidden[h] = Math.Tanh(z);
            }
            return hidden;
        }

        private double Output(double[] hidden)
        {
            double z = v[6];
            for (int h = 0; h < 6; h++) z += v[h] * hidden[h];
            return 1 / (1 + Math.Exp(-Math.Clamp(z, -40, 40)));
        }

        internal double Predict(double[] x) => Output(Hidden(x));

        internal void Fit(Example[] train)
        {
            const double rate = .02;
            for (int epoch = 0; epoch < 100; epoch++)
            foreach (var example in train)
            {
                var hidden = Hidden(example.X);
                double error = Output(hidden) - (example.Correct ? 1 : 0);
                for (int h = 0; h < 6; h++)
                {
                    double gradient = error * v[h] * (1 - hidden[h] * hidden[h]);
                    for (int k = 0; k < 5; k++) w[h, k] -= rate * gradient * example.X[k];
                    w[h, 5] -= rate * gradient;
                    v[h] -= rate * error * hidden[h];
                }
                v[6] -= rate * error;
            }
        }
    }
}
