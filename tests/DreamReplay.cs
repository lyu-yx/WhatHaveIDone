using System.IO;
using System.Text;
using System.Text.Json;
using WhatHaveIDone;

internal static class DreamReplay
{
    internal static readonly string[][] Cases =
    [
        ["图书提醒","读者收不到到期提醒，找到漏发原因并决定下一步。",
         "最初猜测是邮箱拒收。","排查记录显示 240 条提醒中 17 条未进入队列，这 17 条都没有任何投递记录。",
         "我决定先修复入队逻辑，暂缓更换邮件供应商。","单元测试通过。真实投递尚未验证。",
         "下一步用沙箱账户重放这 17 条，确认每条恰好收到一次。"],
        ["材料实验","选择湿度传感器封装方案，区分数据与推断。",
         "早期假设甲更耐久。","第一轮甲误差 2%，乙误差 3%，但甲在低温环境，乙在常温。",
         "同事建议马上换甲。","我没有批准更换。先在同温条件下随机重测两个方案。",
         "耐久性尚无长期数据，不要把短期误差当寿命。"],
        ["课程规划","决定要不要报名周末训练营。",
         "周六可能参加训练营。","报名截止日期未知。","有人建议立刻付款。",
         "我只是在考虑，并没有确认报名。","先问清退款规则和周日能否补课，拿到答复后再决定。"]
    ];
    internal static (Workspace w,Direction d,Hit[] hits) Fixture(string path,int index)
    {
        var rows=index==3?Enumerable.Range(0,102).Select(i=>i switch {
            0=>"动画课演示",1=>"应当保留哪种学习反馈，为什么？",2=>"最初以为更长的说明会提高成绩。",
            35=>"试测中，长说明组得分 78，短说明组 71。两组使用了不同试卷。",
            48=>"我们不能从这次结果确认长说明更好。",
            75=>"我决定用同一套试卷重新随机分组，先不改正式课程。",
            85=>"尚未完成复测，等待伦理审阅通过。",
            _=>"更改背景图颜色，第"+i+"次。"}).ToArray():Cases[index];
        var w=new Workspace();
        var d=new Direction{Name=rows[0],Goal=rows[1],Projects=["demo"]};
        w.Directions.Add(d);
        var ev=new List<Evidence>();
        if(index==3)w.Directions.Add(new(){Name="更换背景",Projects=["demo"]});
        using(var fs=File.Create(path))
        {
            for(int i=2;i<rows.Length;i++)
            {
                var line=rows[i];var bytes=Encoding.UTF8.GetBytes(line);
                ev.Add(new(EvidenceIndex.Hash($"demo-{index}-{i}"),fs.Position,bytes.Length,EvidenceIndex.Hash(line),
                    (index==3?i is 2 or 48 or 75:index==0?i is 2 or 4 or 6:i is 2 or 5 or 6)?"user":"assistant",DateTimeOffset.UnixEpoch.AddMinutes(i),line));
                if(index==3 && i is 35 or 48 or 75 or 85)d.Materials.Add(ev.Last().Id);
                fs.Write(bytes);fs.WriteByte(10);
            }
        }
        var source=new Transcript(path,"demo","synthetic","Codex","demo",ev.ToArray());
        w.Notes.Add(new("earlier","demo",d.Id,"历史假设",rows[2],[ev[0].Id],DateTimeOffset.UnixEpoch));
        w.Reviewed.Add(d.Id+ev[0].Id);
        return(w,d,ev.Select(e=>new Hit(source,e)).Reverse().ToArray());
    }
    public static async Task Run(bool live,int count,string folder,int start=0)
    {
        Directory.CreateDirectory(folder);
        RequestBudget.Folder=folder;
        var opts=new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        int remaining=Math.Min(count,4);
        for(int i=start;i<remaining;i++)
        {
            string path=Path.Combine(folder,"synthetic-"+i+".txt");
            var (w,d,hits)=Fixture(path,i);
            var draft=DreamEngine.Prepare(w,d,"demo",hits)!;
            if(i==3 && (draft.Hits.Length!=4||draft.Prompt.Contains("背景图"))) throw new Exception("scope check");
            var before=ContextBuilder.Build(w,d,"demo");
            Console.WriteLine($"Case {i}: {draft.Hits.Length} verified inputs, chars {draft.Prompt.Length}");
            if(!live)continue;
            if(draft.Prompt.Contains(path)||draft.Prompt.Contains(":\\")||draft.Prompt.Contains("AIza"))throw new InvalidOperationException();
            try
            {
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(75));
                var batch=await GeminiClient.DreamAsync(draft.Prompt,false,limit.Token);
                File.WriteAllText(Path.Combine(folder,$"reply-{i}.json"),JsonSerializer.Serialize(batch,opts));
                int staged=DreamEngine.Stage(w,draft,batch);
                var pending=ContextBuilder.Build(w,d,"demo");
                int applied=0;
                foreach(var p in w.Pending.ToArray())
                {
                    var current=w.Pending.FirstOrDefault(q=>q.Key==p.Key);
                    if(current!=null && ChangeValidator.Valid(w,current,hits))
                    {ChangeValidator.Apply(w,current,hits);applied++;}
                }
                var after=ContextBuilder.Build(w,d,"demo");
                var report=new {staged,applied,before,pending,after,ids=hits.Select(h=>new{h.Entry.Id,h.Entry.Text})};
                File.WriteAllText(Path.Combine(folder,$"case-{i}.json"),JsonSerializer.Serialize(report,opts));
                Console.WriteLine($"staged={staged} applied={applied} pendingUnchanged={before==pending}\n{after}");
            }
            catch(Exception err)
            {
                Console.WriteLine($"{err.GetType().Name} {GeminiClient.RedactSecrets(err.Message)}");
                if(err.Message.Contains("429")||err.Message.Contains("HTTP")||err.Message.Contains("网络"))break;
            }
        }
        var (state,dir,records)=Fixture(Path.Combine(folder,"probe.txt"),0);
        var fake=new Proposal("demo",dir.Id,0,"决策","已决定改用新供应商",[records[0].Entry.Id],"引用真实但结论错误");
        Console.WriteLine("False claim with real reference accepted by validator: "+ChangeValidator.Valid(state,fake,records));
        var longRec=records[0] with {Entry=records[0].Entry with {Text=new string('字',500)+"关键结论"}};
        Console.WriteLine("Tail present in prompt: "+DreamEngine.Prepare(state,dir,"demo",[longRec])!.Prompt.Contains("关键结论"));
        var second=new Direction{Name="其他方向",Goal="准备旅行",Projects=["demo"]};
        state.Directions.Add(second);
        Console.WriteLine("Other direction receives same project inputs: "+(DreamEngine.Prepare(state,second,"demo",records)?.Hits.Length));
    }
}