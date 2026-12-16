using System.IO;
using System.Text;
using System.Reflection;
using WhatHaveIDone;

internal static class V4
{
    public static void CheckAll(string dir, Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(dir,"migration")).FullName;
        var legacy=Path.Combine(root,"memory.json");
        var old=new MemoryDocument { SchemaVersion=3, AutoSyncsToday=150, ApiCallsToday=150 };
        for(int i=0;i<17;i++)old.Topics.Add(new(){TopicId="topic"+i,Title="同名",NextGoals=["准备材料","任务二","任务三","任务四","任务五"]});
        for(int i=0;i<61;i++)old.ArchivedTopics.Add(new(){TopicId="old"+i});
        for(int i=0;i<6;i++)old.PriorityLinks.Add(new(){Text="下一步工作"+i,TopicId="topic"+i});
        AtomicJson.Save(legacy,old);
        string before=File.ReadAllText(legacy);
        var store=new MemoryStore(root);
        var doc=store.Open();
        check(!store.ReadOnly && doc.SchemaVersion==5 && doc.Topics.Count==17 && doc.ArchivedTopics.Count==61 &&
            doc.PriorityLinks.Count==6 && doc.Topics.All(t=>t.NextGoals.Count==5) && doc.AutoSyncsToday==150,"M02 boundary migration");
        check(File.ReadAllText(legacy)==before,"M02 source unchanged");
        var competing=new MemoryStore(root);
        var stale=competing.Open();
        doc.CurrentFocus="new";
        check(store.Save(doc) && !competing.Save(stale),"M05 stale version rejected");
        check(new MemoryStore(root).Open().CurrentFocus=="new","M05 persisted generation");
        File.WriteAllText(Path.Combine(store.Folder,"current.json"),"{");
        var recovered=new MemoryStore(root);
        check(recovered.Open().Topics.Count==17 && recovered.ReadOnly,"M04 damaged pointer fallback");
        var invalid=Directory.CreateDirectory(Path.Combine(dir,"invalid")).FullName;
        AtomicJson.Save(Path.Combine(invalid,"memory.json"),new MemoryDocument{SchemaVersion=99});
        var blocked=new MemoryStore(invalid);
        blocked.Open();
        check(blocked.ReadOnly && !blocked.Save(old),"M01 unknown schema protected");

        var w=new Workspace();
        var now=DateTimeOffset.Now;
        var d=new Direction{Name="开发",Goal="支持独立手动同步",Projects=["dev"]};
        var d2=new Direction{Name="科研",Goal="验证",Projects=["paper"]};
        w.Directions.AddRange([d,d2]);
        d.Items.Add(new(){Text="上线复核",Project="dev",Pinned=true});
        d.Items.Add(new(){Text="已做",Project="dev",State="已完成"});
        d2.Items.Add(new(){Text="OTHER_PROJECT",Project="paper"});
        var rank=DirectionEngine.Rank(w,now);
        check(rank.Length==2&&rank[0].Item.Pinned&&rank[0].Why=="用户置顶","D07 rank and filter");
        check(!ContextBuilder.Build(w,d,"dev").Contains("OTHER_PROJECT")&&ContextBuilder.Build(w,d,"paper")=="","H01 project scope");
        check(!DisclosureFilter.Clean("Bearer fake_token_123").Contains("fake_token_123"),"H02 synthetic credential");
        var path=Path.Combine(dir,"evidence.jsonl");
        var lines=Enumerable.Range(1,100).Select(i=>"{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":\"实验记录"+i.ToString("D3")+"\"}}").ToArray();
        File.WriteAllText(path,string.Join("\r\n",lines)+"\r\n",new UTF8Encoding(true));
        var parser=typeof(SessionReader).GetMethod("ParseCodexFileIncremental",BindingFlags.NonPublic|BindingFlags.Static)!;
        object?[] args=[new FileInfo(path),null,null];
        parser.Invoke(null,args);
        var batch=(List<Evidence>)args[2]!.GetType().GetField("Batch")!.GetValue(args[2])!;
        var t=new Transcript(path,"dev","session","Codex","demo",batch.ToArray());
        var hits=MemorySearch.Find([t],"dev","实验记录035").ToArray();
        check(batch.Count==100&&hits.Length==1&&hits[0].Verified(),"E02 early evidence with BOM and CRLF");
        check(!MemorySearch.Find([t],"paper","035").Any(),"H01 evidence isolation");
        var draft=DreamEngine.Prepare(w,d,"dev",hits)!;
        var suggestion=new DreamEngine.Result("待核实","复查记录","原始证据",[hits[0].Entry.Id],null);
        bool rejected=false;
        try{DreamEngine.Stage(w,draft,new([suggestion,suggestion with {Sources=["notallowed"]}]));}
        catch(InvalidOperationException){rejected=true;}
        check(rejected && w.Pending.Count==0,"R03 invalid batch rolled back");
        check(DreamEngine.Stage(w,draft,new([suggestion]))==1 && w.Notes.Count==0,"R04 pending only");
        var p=w.Pending.Single();
        d.Revision++;
        check(!ChangeValidator.Valid(w,p,hits),"R05 stale proposal rejected");
        d.Revision--;
        ChangeValidator.Apply(w,p,hits);
        check(w.Committed.Count==1 && w.Notes.Count==1 && !w.Pending.Any(),"R04 accept with evidence");
        check(ChangeValidator.Undo(w,w.Notes.First()) && w.Notes.First().Revoked,"R06 undo");
        check(!ChangeValidator.Valid(w,p,hits),"R06 duplicate blocked");
        File.WriteAllText(path,File.ReadAllText(path).Replace("035","999"),new UTF8Encoding(true));
        check(!hits[0].Verified(),"E05 same length replacement");
        w.Forget(w.Notes[0]);
        check(w.Forgotten.Count==1 && !ProjectResolver.Resolve(w,[t]).Single().Rows.Any(x=>x.Id==p.Sources[0]),"R08 direction exclusion");
        ProjectResolver.Link(w,"alias","dev");
        check(ProjectResolver.Resolve(w,[t with {Project="alias"}]).Single().Project=="dev","D02 explicit alias");
        w.ProjectAliases.Clear();
        check(ProjectResolver.Resolve(w,[t with {Project="alias"}]).Single().Project=="alias","D02 undo alias");
        d.Progress=now.AddDays(-8);
        var history=Enumerable.Range(1,3).Select(i=>new Hit(t,batch[i] with {Time=now.AddDays(-i)})).ToArray();
        check(DirectionEngine.Review(d,history,now),"D08 review after seven days");
        d.Snooze=now.AddDays(7);
        check(!DirectionEngine.Review(d,history,now),"D08 snooze");
        d.Snooze=default;
        var related=new Direction{Name="另一条路线",Projects=["dev"],Items=[new(){Text="关联任务",Project="dev"}]};
        w.Directions.Add(related);
        w.Join(related,d);
        check(w.Directions.Count==2 && d.Items.Count==3,"D04 merge directions");
        var copy=MemoryStore.Clone(new(){Work=w}).Work;
        copy.Split(copy.Directions.Single(x=>x.Id==d.Id));
        check(copy.Directions.Count==3 && copy.Directions.Single(x=>x.Id==related.Id).Items.Single().Text=="关联任务","D04 undo merge after reload");
        var config=new AppSettings{BackgroundEstimatedTokenBudget=30000};
        check(!DreamScheduler.Eligible(config,w,now,true),"R01 off by default");
        config.EnableAutoDream=true;
        check(!DreamScheduler.Eligible(config,w,now,false)&&DreamScheduler.Eligible(config,w,now,true),"R01 requires idle");
        w.LastDream=now;
        check(!DreamScheduler.Eligible(config,w,now,true),"R01 no repeated run");
        RequestBudget.Folder=root;
        UserOptions.Current=new(){DailyCallLimit=1};
        RequestBudget.Reserve("auto",10,20,now);
        bool limited=false;
        try{RequestBudget.Reserve("background-dream",10,20,now);}
        catch(InvalidOperationException){limited=true;}
        RequestBudget.Reserve("manual",10,20,now);
        check(limited&&File.ReadAllLines(Path.Combine(root,"usage.log")).Length==2,"A05 manual survives background cap");
        RequestBudget.Folder=null;
        var rec=new SessionRecord("session","id","Codex","demo","dir",dir,path,now,now,100,100,false,"",[]);
        EvidenceIndex.Configure(root);
        EvidenceIndex.Update(path,rec,batch,false);
        EvidenceIndex.Persist(new FileInfo(path));
        check(EvidenceIndex.TryRestore(new FileInfo(path)),"E06 restore shard");
        File.AppendAllText(path," ");
        check(!EvidenceIndex.TryRestore(new FileInfo(path)),"E06 invalidate modified shard");
        EvidenceIndex.ClearShards();
        var empty=MemoryEngine.AnalyzePendingWork([rec with {LastActivity=now.AddDays(-5)}],new(),TimeSpan.FromHours(3),true);
        check(empty.Items.Count==0,"E08 empty window stays empty");
        var map=MindMapEngine.BuildAutoWorkspaceSheet(new(){Work=w},[]);
        check(map.Root.Children.Any(x=>x.Label=="开发"),"U02 direction map");
        var loaded=MemoryStore.Clone(new(){Work=w});
        check(loaded.Work.Directions.Count==2&&loaded.Work.Forgotten.Count==1,"M02 direction round trip");
    }
}
