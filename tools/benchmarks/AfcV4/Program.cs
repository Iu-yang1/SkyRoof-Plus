using System.Text.Json;
using SkyRoof.AFC;

if (args.Length > 0 && args[0] == "--ssb-ml")
{
    string learningReport = SsbLearningTrial.Run();
    Console.WriteLine(learningReport);
    if (args.Length > 1) File.WriteAllText(args[1], learningReport);
    return;
}

if(args.Length==3&&args[0]=="--ssb-corpus")
{
    string corpusReport=SsbLearningTrial.RunCorpus(args[1]);
    Console.WriteLine(corpusReport);
    File.WriteAllText(args[2],corpusReport);
    return;
}

if(args.Length==3&&args[0]=="--ssb-stream")
{
    string streamReport=SsbStreamTrial.Run(args[1]);
    Console.WriteLine(streamReport);
    File.WriteAllText(args[2],streamReport);
    return;
}

if(args.Length==4&&args[0]=="--burst")
{
    string burstReport=BurstTrial.Run(args[1],int.Parse(args[2]));
    Console.WriteLine(burstReport);
    File.WriteAllText(args[3],burstReport);
    return;
}

if(args.Length==3&&args[0]=="--burst-speech")
{
    string burstSpeechReport=BurstTrial.RunSpeech(args[1]);
    Console.WriteLine(burstSpeechReport);
    File.WriteAllText(args[2],burstSpeechReport);
    return;
}

if(args.Length==2&&args[0]=="--carrier-estimators")
{
    string estimatorReport=CarrierEstimatorTrial.Run();
    Console.WriteLine(estimatorReport);
    File.WriteAllText(args[1],estimatorReport);
    return;
}

if(args.Length==2&&(args[0]=="--modes"||args[0]=="--reuse-modes"))
{
    string modeReport=ModeMatrix.Run(args[0]=="--reuse-modes");
    Console.WriteLine(modeReport);
    File.WriteAllText(args[1],modeReport);
    return;
}

const int trials = 24;
var results = new List<object>();
foreach (int cn0 in new[] { 15, 20, 25, 30, 35, 40 })
foreach (int wpm in new[] { 0, 25, 40 })
foreach (int latency in args.Length>1?new[] { int.Parse(args[1]) }:new[] { 0,250,1000 })
{
    var group = Enumerable.Range(0,trials)
        .Select(i => CwTrial.Run(20261204+i,cn0,wpm,latency,i%2==0?1:-1))
        .ToArray();
    results.Add(CwTrial.Summarize(cn0,wpm,latency,group));
}
var noise = Enumerable.Range(0,48).Select(i=>CwTrial.Run(42300+i,null,25,250,1)).ToArray();
var report = new { Seed=20261204, TrialsPerGroup=trials,
    Definition="RF residual error <=10 Hz; lock is controller Locked; applied is actual CAT residual <=10 Hz. Noise-only runs 2 seconds each.",
    Groups=results, NoiseOnly=new { Trials=noise.Length, Seconds=noise.Length*2,
        FalseLocks=noise.Count(x=>x.WrongLock), FalseCatWrites=noise.Sum(x=>x.Writes) } };
string json=JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true});
Console.WriteLine(json);
if(args.Length>0) File.WriteAllText(args[0],json);
