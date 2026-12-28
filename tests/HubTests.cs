using System.IO;
using WhatHaveIDone;

internal static class HubTests
{
    internal static void Run(string dir,Action<bool,string> check)
    {
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(dir,name)).FullName;
        string a=Folder("firstPC"),b=Folder("secondPC"),shared=Folder("sync");
        var first=new MemoryDocument();
        var second=new MemoryDocument();
        var pref=new UserPreference{Title="语气",Rule="使用简练中文"};
        first.Work.Preferences.AddRange([pref,new(){Title="不要传",Rule="private",Shared=false},new(){Title="不传原生文件",Rule="native",OriginKey="file"}]);
        check(MemoryExchange.Sync(a,first.Work).Length==0 && !Directory.GetFiles(shared).Any(),"sync opt-in only");
        foreach(var folder in new[]{a,b})File.WriteAllText(MemoryExchange.Config(folder),shared);
        MemoryExchange.Sync(a,first.Work);
        var packet=MemoryExchange.Sync(b,second.Work).Single();
        check(packet.Items.Length==1 && packet.Items.Single().Rule==pref.Rule,"sync exports visible intentional preferences");
        var review=MemoryExchange.Review(second.Work,[packet]).Single();
        check(second.Work.Preferences.Count==0 && MemoryExchange.Decide(second,review,true) &&
              !MemoryExchange.Decide(second,review,true),"external rows require approval and cannot replay");
        var local=second.Work.Preferences.Single();
        check(local.Rule==pref.Rule && MemoryExchange.Export(second.Work,"b").Items.Length==0,"no forwarding peer records");
        pref.Rule="默认英文回答";
        MemoryExchange.Sync(a,first.Work);
        review=MemoryExchange.Review(second.Work,MemoryExchange.Sync(b,second.Work)).Single();
        local.Locked=true;
        check(!MemoryExchange.Decide(second,review,true),"locked local cannot be overwritten");
        local.Locked=false;
        local.Rule="有新的本地修改";
        check(!MemoryExchange.Decide(second,review,true),"concurrent local edit wins over old preview");
        check(MemoryExchange.Decide(second,review,false) && local.Rule=="有新的本地修改","dismiss peer proposal");
        var w=first.Work;
        w.Directions.Add(new Direction{Id="d",Name="test",Sessions=["s"]});
        w.Core.Add(new("i","s","Codex","test",DateTimeOffset.Now,"决策","技术决策：使用 SQLite 保存项目索引","","",["src"],null));
        var suggestion=MemoryExchange.Review(w,[]).Single();
        check(MemoryExchange.Decide(first,suggestion,true)&&w.Notes.Single().DirectionId=="d","technical decision scoped to unique project");
        check(HistoryPreferences.Signals("以后引入新依赖先问我").Contains("dependency") &&
            !HistoryPreferences.Signals("本次引入新依赖先问我").Contains("dependency"),"long-term dependency gate");
        ClientReceipt.Log(dir,"codex","完整快照","v1",true);
        var time=ClientReceipt.Read(Path.Combine(dir,"MemoryV5"),"codex")!.Delivered;
        ClientReceipt.Log(dir,"codex","无变化","v1");
        check(time!=null && ClientReceipt.Read(Path.Combine(dir,"MemoryV5"),"codex")!.Delivered==time,"checking is not delivery");
        check(MemoryAdapter.Find("copilot")!.Decode(new(){["hook_event_name"]="UserPromptSubmit",["cwd"]="D:/Work",["session_id"]="s"})!=null,"compatible Copilot prompt");
    }
}
