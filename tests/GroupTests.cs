using WhatHaveIDone;

internal static class GroupTests
{
    public static void Run(Action<bool,string> check)
    {
        var doc=new MemoryDocument();
        var w=doc.Work;
        Direction Copy(string id,string path)
        {
            var d=new Direction{Id=id,Name=id,WorkspaceRoots=[path]};
            w.Directions.Add(d);
            return d;
        }
        var a=Copy("a",@"D:\work\thesis_claude_1010");
        var b=Copy("b",@"D:\work\thesis_claude_1022");
        var c=Copy("c",@"D:\work\thesis_1024_final_compress");
        var rare=Copy("supplementary",@"D:\other\thesis_claude_1010");
        check(ProjectGroups.Build(w).Single(x=>x.Contains(a.Id)).Members.Length==3 &&
            ProjectGroups.Build(w).Single(x=>x.Contains(rare.Id)).Members.Length==1,"version siblings grouped without unrelated directory");
        check(ProjectGroups.FamilyKey(@"D:\work\test_1010")==null && ProjectGroups.FamilyKey(@"D:\work\paper_2026")==null,"generic/date false positives rejected");
        var one=a.WorkspaceRoots.Single();
        var two=b.WorkspaceRoots.Single();
        w.Facts.AddRange([
            new("style","h",a.Id,"场景规范","Writing style","Keep the original phrasing.","Claude",CopyRoot:one),
            new("build","x",a.Id,"编译方式","编译","RUN_PRIVATE_BUILD","Claude",CopyRoot:one),
            new("lookup","y",a.Id,"路径参考","文件","PRIVATE_FILE","Claude",one+@"\one.tex",CopyRoot:one),
            new("my","m",a.Id,"场景规范","写作","不要传出","Claude",Shared:false),
            new("mine","n",b.Id,"编译方式","编译","RUN_SECOND","Codex",CopyRoot:two)]);
        var brief=SceneSyncEngine.Brief(doc,b,false,two);
        check(brief.Contains("original phrasing")&&brief.Contains("RUN_SECOND")&&!brief.Contains("PRIVATE")&&!brief.Contains("one.tex")&&!brief.Contains("不要传出"),"shared style but isolated paths and commands");
        check(SceneSyncEngine.Brief(doc,a,false,one).Contains("one.tex")&&!SceneSyncEngine.Brief(doc,a,false).Contains("RUN_PRIVATE_BUILD"),"no inferred copy by ID");
        ProjectGroups.Split(w,"a","b");
        check(!SceneSyncEngine.Brief(doc,b,false,two).Contains("original phrasing") && ProjectGroups.Build(MemoryStore.Clone(doc).Work).Length==3,"undo survives reload");
        ProjectGroups.Merge(w,"b","a");
        check(ProjectGroups.Build(w).Single(g=>g.Main==a).Members.Length==3 && w.Directions.Count==4 && w.Facts.Last().DirectionId=="b","manual multi-merge keeps owners");
        check(ProjectGroups.Classify("目标感知研究")=="学术与论文" && ProjectGroups.Classify("A 股回测研究")=="量化与金融" &&
            ProjectGroups.Classify("签证")=="生活与事务" && ProjectGroups.Classify("桌面开发")=="开发与工具","classification is visual only");
        b.WorkspaceRoots.Add(@"D:\work\thesis_claude_1025");
        b.Sessions=["first","second"];
        b.SessionRoots["first"]=two;
        b.SessionRoots["second"]=@"D:\work\thesis_claude_1025";
        b.CurrentCopy=one+@"\one.tex";
        w.Facts.Add(new("mislinked","y",b.Id,"路径参考","文件","OLD_FILE","Claude",b.CurrentCopy,CopyRoot:one));
        w.Facts.Add(new("unbound","j",b.Id,"编译方式","文件","UNBOUND_BUILD","Claude"));
        var strict=SceneSyncEngine.Brief(doc,b,false,two);
        check(strict.Contains("RUN_SECOND") && !strict.Contains("OLD_FILE") && !strict.Contains("one.tex") &&
            !strict.Contains("UNBOUND_BUILD") && strict.Contains("first") && !strict.Contains("second"),
            "multi-root history and current copy fail closed");
        var local=new MemoryDocument();
        local.Work.Preferences.Add(new(){Title="Private",Rule="Never put PRIVATE here",Shared=false});
        var p=new UserPreference{Title="Writing style",Rule="Please retain the original phrasing."};
        local.Work.Preferences.Add(p);
        var draft=DreamEngine.PrepareSummaries(local.Work)!;
        var reply=new DreamEngine.Batch([new("摘要","写作风格","尽量保留原文。",["1"],null)]);
        check(!draft.Prompt.Contains("PRIVATE")&&DreamEngine.CacheSummaries(local.Work,draft,reply)==1,"cache validated Chinese presentation only");
        var saved=MemoryStore.Clone(local);
        check(DreamEngine.PrepareSummaries(saved.Work)==null && saved.Work.Preferences.Last().Rule==p.Rule,"unchanged cache survives serialization");
        p.Rule+=" One more condition.";
        check(DreamEngine.PrepareSummaries(local.Work)!=null&&DreamEngine.CacheSummaries(local.Work,draft,reply)==0,"changed hash invalidates old response");
    }
}
