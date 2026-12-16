using System.Diagnostics;
using WhatHaveIDone;
internal static class Perf
{
    public static void Run()
    {
        var random=new Random(321);
        string[] agents=["Claude Code","Codex","Antigravity"];
        var now=DateTimeOffset.Now;
        var docs=Enumerable.Range(0,1000).Select(i=>new Transcript("synthetic","demo","s"+i,agents[i%3],"demo",
            Enumerable.Range(0,100).Select(j=>new Evidence($"{i}_{j}",0,0,"","user",now.AddMinutes(-i),
              new string((char)random.Next(65,91),1000)+$" 决策编号{i:D4} key_{i:D4}_{j:D2}")).ToArray())).ToArray();
        for(int k=0;k<4;k++)
        {
            int hits=0;
            var times=new List<double>();
            for(int i=-5;i<100;i++)
            {
                int target=random.Next(1000);
                var q=k==0?$"决策编号{target:D4}":k==3?"no_match_321":$"key_{target:D4}_35";
                var watch=Stopwatch.StartNew();
                var result=MemorySearch.Find(docs,"demo",q,k==2?agents[target%3]:"",k==2?now.AddDays(-1):null).Take(5).ToArray();
                watch.Stop();
                if(i<0)continue;
                times.Add(watch.Elapsed.TotalMilliseconds);
                if(k==3?result.Length==0:result.Any(x=>x.Source.Session=="s"+target))hits++;
            }
            var p95=times.Order().ElementAt(94);
            Console.WriteLine($"Q{k} rows=100000 runs=100 p95_ms={p95:F2} correct={hits}");
            if(hits<95||p95>300)Environment.ExitCode=1;
        }
    }
}
