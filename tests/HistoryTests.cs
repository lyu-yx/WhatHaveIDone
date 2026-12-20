using WhatHaveIDone;

internal static class HistoryTests
{
    internal static void Run(Action<bool,string> check)
    {
        string[] enabled=["Codex","Antigravity"];
        var m=new MemoryDocument();
        var w=m.Work;
        var d=new Direction{Sessions=["a","b"],Name="窗口"};
        w.Directions.Add(d);
        Instruction Row(string id,string agent,string text)=>new(id,id,agent,"demo",DateTimeOffset.Now,"纠正",text,"","",[id],null);
        w.Core.Add(Row("a","Codex","我希望好用是第一标准"));
        var batch=new HistoryBatch();
        HistoryPreferences.Sync(m,batch,enabled);
        check(w.Facts.Count==0,"single request not a stable preference");
        w.Core.Add(Row("b","Antigravity","我希望美观和易用是第一要义"));
        HistoryPreferences.Sync(m,batch,enabled);
        check(w.Facts.Single().Source.Contains("Codex")&&w.Facts.Single().Source.Contains("Antigravity"),"both agents credited once");
        check(!HistoryPreferences.Sync(m,batch,enabled),"local backfill idempotent");
        check(CodexHistory.UserText("""{"type":"reasoning","content":[]}""")=="","no reasoning read");
        check(CodexHistory.UserText("""{"type":"userMessage","content":[{"type":"text","text":"用户文字"},{"type":"image"}]}""")=="用户文字","only text from user");
        foreach(string key in new[]{"one","two"})batch.Slices[key]=new("hash","",["weekly.style"]);
        HistoryPreferences.Sync(m,batch,enabled);
        check(w.Facts.Count==2&&w.Preferences.Count==0 && w.Directions.Any(x=>x.Name=="周报与汇报"),"separate report context");
        var draft=DreamEngine.PrepareHistory(w,enabled)!;
        check(draft!=null && draft.Prompt.Length<=6000,"scoped history prompt");
        var proposal=new DreamEngine.Result("项目偏好","阅读体验","优先确保界面可读性",["1","2"],null);
        check(!DreamEngine.ApplyHistory(w,draft!,new([proposal with { Sources=["1","1"] }]),enabled)&&w.Reviewed.Count==0,"reject fake repetition");
        check(DreamEngine.ApplyHistory(w,draft!,new([proposal]),enabled)&&DreamEngine.PrepareHistory(w,enabled)==null,"reviewed history skipped");
        check(w.Facts.Last().EvidenceIds?.Length==2,"history references retained");
    }
}
