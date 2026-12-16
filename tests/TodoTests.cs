using WhatHaveIDone;
internal static class TodoTests
{
    public static void Run(Action<bool,string> check)
    {
        var t=new TopicThread{TopicId="demo",Title="项目",Category="工程开发",NextGoals=["核对交付材料"]};
        var m=new MemoryDocument{SchemaVersion=5,Topics=[t],PriorityLinks=[
            new(){TopicId="demo",Text="探讨是否需要优化"},
            new(){TopicId="demo",Text="探讨是否需要优化"}]};
        check(PriorityBoard.Prepare(m)&&m.PreviousPriorities.Count==1&&m.PriorityLinks.Count==0,"legacy suggestions collapsed");
        check(PriorityBoard.Add(m,"收齐资料后填表","个人生活"),"manual add");
        check(!PriorityBoard.Add(m," 收齐资料后填表。 ","个人生活"),"duplicate normalized");
        check(PriorityBoard.Add(m,"收齐资料后填表","日常工作"),"categories isolated");
        var patch=new MemoryEvolutionPatch{PriorityItems=[new(){TopicId="demo",Text="核对交付材料"}]};
        for(int i=0;i<10;i++) MemoryEngine.ApplyEvolutionPatch(m,patch,[],[],"test","test");
        check(m.PriorityLinks.Count==2&&t.NextGoals.Count==1,"no model accumulation or goal injection");
        var a=m.PriorityLinks[0];
        MemoryEngine.CompletePriorityLink(m,a);
        check(!m.PriorityLinks[1].IsCompleted&&m.ManuallyCompletedItems.Count==0,"independent completion");
        PriorityBoard.Add(m,t.NextGoals[0],t.Category,t.TopicId);
        var linked=m.PriorityLinks[0];
        MemoryEngine.CompletePriorityLink(m,linked);
        check(t.NextGoals.Count==0&&t.DoneItems.Count==1,"exact topic completion");
        MemoryEngine.ReopenPriorityLink(m,linked);
        PriorityBoard.Remove(m,linked);
        check(t.NextGoals.Count==1&&!m.PriorityLinks.Contains(linked),"unpin keeps topic");
        var sample=MemoryStore.Clone(m);
        PriorityBoard.Add(sample,"另一份材料","个人生活");
        var tasks=sample.PriorityLinks.Where(p=>!p.IsCompleted).ToArray();
        check(PriorityBoard.Merge(sample,tasks[0],tasks[1],"收齐两份材料后填表")&&sample.PriorityLinks.Count(p=>!p.IsCompleted)==1,"explicit merge");
        check(sample.PreviousPriorities.Any(p=>p.Text=="另一份材料"),"merge keeps originals");
        var copy=MemoryStore.Clone(m);
        PriorityBoard.Prepare(copy);
        check(copy.PriorityLinks.Count==2&&copy.PreviousPriorities.Count==2,"persist board");
    }
}
