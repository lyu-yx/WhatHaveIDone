using System.IO;
using WhatHaveIDone;
internal static class CostTests
{
    internal static void Run(string root,Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,"cost")).FullName;
        var when=new DateTimeOffset(new DateTime(2026,12,16,12,0,0,DateTimeKind.Local));
        RequestBudget.Folder=folder;
        UserOptions.Current=new();
        const string hydrogen="gemini-4-hydrogen",lite="gemini-3.5-flash-lite";
        bool Refused(Action action)
        {
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        var b=MemoryBudget.Read(folder,when);
        check(b.Limit==8 && b.AutoBalance==6 && b.Balance==8,"$8 cap reserves $2 for manual");
        var t=MemoryBudget.Reserve("auto",lite,"中文",4096,when)!;
        check(MemoryBudget.Read(folder,when).Pending==t.Reserved,"charge before dispatch");
        MemoryBudget.Settle(t,200,"""{"usageMetadata":{"promptTokenCount":1000,"totalTokenCount":4000,"thoughtsTokenCount":800}}""");
        check(MemoryBudget.Read(folder,when).All==0.0078m,"Flash Lite includes thoughts once");
        var alt=MemoryBudget.Reserve("dream",hydrogen,"a",2000,when)!;
        MemoryBudget.Settle(alt,200,"""{"usageMetadata":{"totalTokenCount":1700}}""");
        check(MemoryBudget.Read(folder,when).All==0.02055m,"missing split use high price");
        var unknown=MemoryBudget.Reserve("manual",hydrogen,"a",4096,when)!;
        MemoryBudget.Settle(unknown,503,"{}");
        check(MemoryBudget.Read(folder,when).Pending==unknown.Reserved,"no response keeps reserve");
        check(MemoryBudget.Read(folder,when.AddDays(1)).Today==0 && MemoryBudget.Read(folder,when.AddDays(1)).All>0,"midnight preserves monthly cost");
        check(MemoryBudget.Read(folder,when.AddMonths(1)).All==0,"month boundary");
        File.WriteAllText(Path.Combine(folder,"opening-2026-12.json"),"5.99");
        check(Refused(()=>MemoryBudget.Reserve("auto",lite,"new",4096,when)),"auto cap");
        check(MemoryBudget.Reserve("manual",hydrogen,"manual",4096,when)!=null,"manual reserve available");
        File.WriteAllText(Path.Combine(folder,"opening-2026-12.json"),"7.99");
        foreach(string kind in new[]{"auto","manual","dream","background-dream"})
            check(Refused(()=>MemoryBudget.Reserve(kind,hydrogen,"request",4096,when)),kind+" limited");
        check(MemoryBudget.Reserve("map",hydrogen,"other",4096,when)==null,"separate map");
        check(Refused(()=>MemoryBudget.Reserve("manual","unknown","x",4096,when)),"unknown model");
        File.AppendAllText(Path.Combine(folder,"memory-cost-2026-12.jsonl"),"bad");
        check(Refused(()=>MemoryBudget.Reserve("manual",lite,"test",40,when)),"invalid ledger fail closed");
        var notes=Directory.CreateDirectory(Path.Combine(folder,"Personal")).FullName;
        File.WriteAllText(Path.Combine(notes,"example.json"),"""[{"Title":"算力","Conclusion":"用 GPU 验证","Basis":"合成测试"}]""");
        var w=new Workspace();
        check(PersonalMemory.Load(folder,w).Single().Content.Origin=="我的记忆"&&w.Core.Count==0,"local personal note isolated");
        RequestBudget.Folder=null;
    }
}
