using WhatHaveIDone;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

internal static class FederationTests
{
    public static void Run(string root,Action<bool,string> check)
    {
        string home=Directory.CreateDirectory(Path.Combine(root,"test-profile")).FullName;
        string memory=Directory.CreateDirectory(Path.Combine(home,".claude","projects","demo","memory")).FullName;
        string user=Path.Combine(memory,"preference.md");
        string reference=Path.Combine(memory,"reference.md");
        string claude=Path.Combine(home,".claude","CLAUDE.md");
        File.WriteAllText(user,"---\nname: 写作\nmetadata:\n  type: user\n  originSessionId: abc\n---\n默认用中文回复");
        File.WriteAllText(reference,"---\nname: 副本\nmetadata:\n  type: reference\n---\n当前副本 `D:\\My Project\\paper.tex`");
        File.WriteAllText(Path.Combine(memory,"feedback.md"),"---\ntype: feedback\n---\n排版时同步两个副本");
        File.WriteAllText(Path.Combine(memory,"MEMORY.md"),"索引");
        string cage=Directory.CreateDirectory(Path.Combine(home,"vm")).FullName;
        var mirror=CageVmSync.BuildLocalMirrorPath(cage,"/home/alice/.claude/projects/demo/memory/specific.md");
        File.WriteAllText(mirror,"---\ntype: project\n---\n虚拟机项目");
        File.WriteAllText(claude,"## 编辑风格\n使用短句\n",new UTF8Encoding(true));
        NativeScan Scan()=>AgentMemoryImporter.Scan(home,cage,["Claude Code"]);
        var scan=Scan();
        check(scan.Rules.Count==5 && scan.Rules.Single(x=>x.Type=="user").Session=="abc","native nested metadata and index exclusion");
        check(!scan.Rules.Single(x=>x.Type=="feedback").Global && scan.Status["cage"]==ScanState.Partial,"local feedback and partial Cage");
        var pref=scan.Rules.Single(x=>x.Type=="user");
        var link=scan.Rules.Single(x=>x.Type=="reference");
        check(link.Copy==@"D:\My Project\paper.tex","reference paths preserved separately");
        var m=new MemoryDocument();
        var w=m.Work;
        w.Core=DigestTests.Example().Core;
        var t=new TopicThread{TopicId="a",Title="论文",SessionIds=["session"]};
        var t2=new TopicThread{TopicId="b",Title="工程",SessionIds=["session"]};
        m.Topics.AddRange([t,t2]);
        check(SceneSyncEngine.Sync(m)&&w.Directions.Count==2&&!SceneSyncEngine.Sync(m),"scene sync idempotent");
        var d=w.Directions[0];
        d.Name="人工标题";
        MemoryEngine.ArchiveTopic(m,t);
        t.ArchivedAt=DateTimeOffset.Now.AddDays(-15);
        SceneSyncEngine.Sync(m);
        check(d.Dormant&&!SceneSyncEngine.Historical(m,"session",DateTimeOffset.Now),"shared session stays active");
        MemoryEngine.RestoreArchivedTopic(m,t);
        SceneSyncEngine.Sync(m);
        check(!d.Dormant && d.Name=="人工标题","scene restore preserves manual name");
        check(AgentMemoryImporter.Apply(w,link,d.Id,false)&&!AgentMemoryImporter.Apply(w,link,d.Id,false),"native fact applied once");
        d.CurrentCopy=link.Copy;
        var other=w.Directions.Single(x=>x!=d);
        w.Join(d,other);
        SceneSyncEngine.Sync(m);
        check(w.Directions.Count==1 && w.Facts.Single().DirectionId==other.Id,"merge keeps imported facts without recreating scene");
        w.Split(other);
        SceneSyncEngine.Sync(m);
        check(w.Directions.Count==2 && w.Facts.Single().DirectionId==d.Id,"split restores scene reference");
        check(!SceneSyncEngine.Brief(m,d,false).Contains("paper.tex")&&SceneSyncEngine.Brief(m,d,true).Contains("paper.tex"),"private scene paths stay local");
        check(AgentMemoryImporter.Apply(w,pref,null,true)&&!AgentMemoryImporter.Apply(w,pref,null,true),"native L4 import idempotent");
        var p=w.Preferences.Single();
        p.Locked=true;
        check(!AgentMemoryImporter.Apply(w,pref with {Hash="new"},null,true) && !PreferenceService.Retire(w,p),"locked survives import and retirement");
        p.Locked=false;
        check(PreferenceService.Stale(p,p.UpdatedAt.AddDays(45))&&!PreferenceService.Stale(p,p.UpdatedAt.AddDays(44)),"quiet 45-day boundary");
        check(PreferenceService.SuggestExit(p,"冲突") && p.Visible && PreferenceService.Retire(w,p,d) && !p.Visible &&
            !AgentMemoryImporter.Apply(w,pref with {Hash="changed"},null,true),"review stays active; retirement cannot resurrect");
        check(PreferenceService.Keep(w,p)&&p.Visible,"restore explicitly");
        File.Move(user,user+".gone");
        check(Scan().Missing(p)&&!new NativeScan().Missing(p),"deletion requires complete scan");
        File.WriteAllText(user,"---\ninvalid");
        check(!Scan().Missing(p),"bad input never treated as deletion");
        p.Rule="预算 $300 · $10 · $& · $$";
        void Distribute()=>PreferenceDistributor.DistributeToPaths(w.Preferences,claude,null,null);
        Distribute();
        p.Rule+=" 追加";
        Distribute();
        check(File.ReadAllText(claude).Contains(p.Rule)&&File.ReadAllBytes(claude).AsSpan().StartsWith(Encoding.UTF8.Preamble),"literal dollars and BOM survive marker replacement");
        check(Scan().Rules.Single(x=>x.Type=="global").Text=="使用短句","managed block cannot loop back");
        p.Shared=false;
        Distribute();
        check(File.ReadAllText(claude).Contains("使用短句")&&!File.ReadAllText(claude).Contains(PreferenceDistributor.StartMarker),"empty shared set removes block");
        File.WriteAllText(claude,PreferenceDistributor.StartMarker+"bad");
        Distribute();
        check(File.ReadAllText(claude)==PreferenceDistributor.StartMarker+"bad","malformed marker left alone");
        check(CoreDigest.Local(w.Core[2] with {Request="我希望增加一个按钮",Outcome="好的"},null)==null,"single request not preference");

        check(CoreDigest.Local(w.Core[2] with {Request="P05 改几个字",Intent="执行请求",Outcome="已改为新版文字。"},null)==null,
            "one-off edit omitted");
        check(CoreDigest.Local(w.Core[2] with {Request="P05 改几个字",Intent="执行请求",Outcome="回归测试已通过。",State="已有回复"},null)!=null,
            "verified edit retained");
        string Call(string tool,string args="{}")=>McpServer.HandleRequestJson(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\""+tool+"\",\"arguments\":"+args+"}}",
            home,()=>[])!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Call("get_current_focus");
        check(!Directory.Exists(Path.Combine(home,"MemoryV5")),"focus does not bootstrap storage");
        var store=new MemoryStore(home);
        store.Open();
        var second=new UserPreference {Title="工具选择",Rule="使用本地工具",Category="工具与算力"};
        w.Preferences.Add(second);
        check(store.Save(m),"federation snapshot persisted");
        using(var mutex=new Mutex(false,MemoryStore.StoreMutexName))
        {
            try { mutex.WaitOne(); } catch(AbandonedMutexException) { }
            try
            {
                var busy=new MemoryStore(home) { LockTimeout=TimeSpan.FromMilliseconds(30) };
                check(Task.Run(()=>busy.ReloadLatest()==null && busy.Warning!=null && !busy.Save(m)).GetAwaiter().GetResult(),
                    "timed-out writer never enters critical section");
            }
            finally { mutex.ReleaseMutex(); }
        }
        string pointer=Path.Combine(home,"MemoryV5","current.json");
        var manifest=File.ReadAllText(pointer);
        for(int i=0;i<100;i++)Call("get_current_focus");
        check(manifest==File.ReadAllText(pointer)&&Call("get_current_focus").Contains(d.Id),"100 focus queries never rewrite memory");
        check(!Call("get_user_preferences","{\"includeDisabled\":true}").Contains(p.Rule) &&
            !Call("get_user_preferences","{\"category\":\"沟通偏好\"}").Contains(second.Rule),"MCP filters markdown as well as JSON");
        check(!Call("get_project_briefing","{\"directionId\":\""+d.Id+"\"}").Contains("paper.tex"),"exact scene privacy");
        Call("retire_user_preference","{\"id\":\""+second.Id+"\",\"reason\":\"已被替代\"}");
        check(store.ReloadLatest()!.Work.Preferences.Last() is {State:PreferenceState.ExitCandidate,Visible:true},"MCP review cannot retire");
        var dream=new Workspace();
        var hidden=new UserPreference{Shared=false,Title="本地",Rule="PRIVATE_SENTINEL"};
        dream.Preferences.Add(hidden);
        dream.Preferences.Add(second);
        Transcript EvidenceFor(string name,string text)
        {
            var path=Path.Combine(home,name+".jsonl");
            File.WriteAllText(path,text);
            var evidence=new Evidence(name,0,Encoding.UTF8.GetByteCount(text),EvidenceIndex.Hash(text),"user",DateTimeOffset.Now,text);
            return new Transcript(path,"demo",name,"Codex","demo",[evidence]);
        }
        var x=EvidenceFor("a","以后每次请先说明测试结果");
        var y=EvidenceFor("b","默认先报告测试结果 D:\\private\\a.txt");
        var draft=DreamEngine.PreparePreferences(dream,[x,y])!;
        check(draft.Prompt.Length<=6000&&!draft.Prompt.Contains("PRIVATE_SENTINEL")&&!draft.Prompt.Contains("private"),"bounded dream input and local privacy");
        var promote=new DreamEngine.Result("晋升","先说明测试结果","两个会话均要求",["1","2"],null);
        var exit=new DreamEngine.Result("退出","不再使用本地工具","新要求",["1"],second.Id);
        check(DreamEngine.StagePreferences(dream,draft,new([promote with {Sources=["1","1"]}]))==0,"one session cannot promote");
        check(DreamEngine.StagePreferences(dream,draft,new([promote,exit]))==2 && dream.Preferences.Count==2,"manual dream only produces proposals");
        second.Locked=true;
        check(!DreamEngine.Decide(dream,dream.PreferenceIdeas.Last(),draft.Hits,true),"recheck lock after staging");
        second.Locked=false;
        second.UpdatedAt=second.UpdatedAt.AddSeconds(1);
        check(!DreamEngine.Decide(dream,dream.PreferenceIdeas.Last(),draft.Hits,true),"recheck version after staging");
        check(DreamEngine.Decide(dream,dream.PreferenceIdeas.First(),draft.Hits,true)&&!dream.Preferences.Last().Visible,"approved promotion starts local");
        var newDraft=DreamEngine.PreparePreferences(dream,[x,y])!;
        DreamEngine.StagePreferences(dream,newDraft,new([exit]));
        File.AppendAllText(y.File,"tail");
        File.WriteAllText(y.File,"edited");
        File.WriteAllText(x.File,"edited");
        check(!DreamEngine.Decide(dream,dream.PreferenceIdeas.Last(),newDraft.Hits,true),"source change invalidates suggestions");

        var scoped = new MemoryDocument();
        var dw=scoped.Work;
        var paper=new Direction {Name="论文",LinkedTopicId="p",Sessions=["one","common"]};
        var code=new Direction {Name="工程",LinkedTopicId="q",Sessions=["two","common"]};
        dw.Directions.AddRange([paper,code]);
        SessionRecord Source(string id,string dir,string agent="Claude Code")=>
            new(id,id,agent,"","",dir,Path.Combine(home,id+".jsonl"),default,default,1,1,false,"",[]);
        var sources=new[]{Source("one",@"D:\paper"),Source("two",@"D:\paper-old"),Source("common",@"D:\fake","Antigravity")};
        check(ProjectScope.RefreshRoots(dw,sources) && !ProjectScope.RefreshRoots(dw,sources),"honor native cwd, refresh idempotently");
        check(ProjectScope.Resolve(dw,@"d:\PAPER\chapters",null,null).Single()==paper &&
            ProjectScope.Resolve(dw,@"D:\paper-old",null,null).Single()==code &&
            ProjectScope.Resolve(dw,@"D:\fake",null,null).Length==0,"no text-inferred root or sibling match");
        check(ProjectScope.Resolve(dw,@"D:\paper",null,code.Id).Length==0,"conflicting selectors never broaden scope");
        var input=new NativeScan();
        input.Status["claude"]=ScanState.Complete;
        input.Rules.Add(pref with {Key="claude:a",Type="feedback",Session="one",Text="PAPER_RULE"});
        input.Rules.Add(pref with {Key="claude:b",Type="feedback",Session="two",Text="CODE_RULE"});
        for(int i=0;i<15;i++)input.Rules.Add(pref with {Key="claude:global"+i,Text=new string('f',1500)+"EXCEPTION_"+i});
        var imported=AgentMemoryImporter.AutoSync(scoped,input,sources);
        check(imported.AddedL3==2 && imported.AddedL4==15 && !AgentMemoryImporter.AutoSync(scoped,input,sources).AnyChange,
            "automatic project and personal preferences, rescan makes no edits");
        dw.Facts.Add(new("private","1",paper.Id,"笔记","私有","SECRET_DRAFT","本人",null,false));
        check(store.Save(scoped),"save isolated scope test data");
        var payload=Call("get_current_focus","{\"cwd\":\"D:/paper/chapter\"}");
        check(payload.Contains("PAPER_RULE")&&!payload.Contains("CODE_RULE")&&!payload.Contains("SECRET_DRAFT"),"MCP scoped preference isolation");
        check(JsonNode.Parse(payload)!["userPreferences"]!.AsArray().Count==15 && payload.Contains("EXCEPTION_14"),"all preferences preserve long exceptions");
        check(!Call("get_current_focus").Contains("PAPER_RULE") && !Call("get_project_briefing","{\"project\":\"论\"}").Contains("PAPER_RULE"),"no project body for index or partial name");
        var setRule=Call("upsert_project_preference","{\"cwd\":\"D:/paper\",\"title\":\"编译方式\",\"rule\":\"使用 XeLaTeX 编译主文件\",\"source\":\"Claude Code\"}");
        check(setRule.Contains("已保存") && Call("get_current_focus","{\"cwd\":\"D:/paper/sub\"}").Contains("XeLaTeX") &&
            !Call("get_current_focus","{\"cwd\":\"D:/paper-old\"}").Contains("XeLaTeX") &&
            !Call("get_user_preferences").Contains("XeLaTeX"),"cross-agent project writes never become global");
        check(Call("upsert_project_preference","{\"cwd\":\"D:/unknown\",\"title\":\"拒绝写入\",\"rule\":\"拒绝写入测试\"}").Contains("未写入"),
            "project write requires unique target");
        var orphan=Source("three",@"D:\NewSubject");
        var native=new NativeScan();
        native.Rules.Add(pref with {Key="elsewhere:c",Session="three",Type="feedback"});
        var orphanDoc=new MemoryDocument();
        var fresh=AgentMemoryImporter.AutoSync(orphanDoc,native,[orphan]);
        check(fresh.AddedL3==1&&fresh.CreatedScenes==1&&!AgentMemoryImporter.AutoSync(orphanDoc,native,[orphan]).AnyChange,
            "native project without topic added once");
        var known=new Direction{Name="New subject",LinkedTopicId="active",Sessions=["three"]};
        orphanDoc.Work.Directions.Add(known);
        ProjectScope.RefreshRoots(orphanDoc.Work,[orphan]);
        check(orphanDoc.Work.Directions.Count==1 && orphanDoc.Work.Facts.Single().DirectionId==known.Id,"native source follows newly linked topic");

        var log=Path.Combine(home,"crash.log");
        File.WriteAllText(log,new string('x',CrashLog.Limit));
        var socket=new System.Net.Sockets.SocketException(995);
        for(int i=0;i<100;i++)CrashLog.Write(log,socket);
        CrashLog.Write(log,new AggregateException(socket,new IOException("other error")));
        check(File.Exists(log+".1")&&File.ReadAllLines(log).Length<50&&File.ReadAllText(log).Contains("other error"),"rotate and retain mixed errors");
    }
}
