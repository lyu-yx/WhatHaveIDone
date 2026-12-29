using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace WhatHaveIDone;
internal sealed class RequestBudget
{
    public string Day {get;set;}="";
    public int Attempts {get;set;}
    public int Estimated {get;set;}
    public DateTimeOffset RetryAt {get;set;}
    private static readonly object Gate=new();
    public static string? Folder;
    public static MemoryBudget.Ticket? Reserve(string purpose,int chars,int maxOut,DateTimeOffset now,string? model=null,string? prompt=null)
    {
        if(Folder==null)throw new InvalidOperationException("费用账本尚未初始化");
        lock(Gate)
        {
            var path=Path.Combine(Folder,"usage.json");
            var s=UserOptions.Current;
            var b=AtomicJson.Load<RequestBudget>(path);
            if(b==null && File.Exists(path))throw new IOException("调用账本不可读");
            b??=new();
            if(b.Day!=now.LocalDateTime.ToString("yyyy-MM-dd"))
            {b.Day=now.LocalDateTime.ToString("yyyy-MM-dd");b.Attempts=b.Estimated=0;}
            bool background=purpose is "auto" or "background-dream";
            if(purpose=="preference-dream" && now<b.RetryAt)
                throw new InvalidOperationException("整理请求仍在冷却期");
            if(background)
            {
                int estimate=chars+maxOut;
                if(now<b.RetryAt||b.Attempts>=s.DailyCallLimit ||
                    (s.BackgroundEstimatedTokenBudget>0 && b.Estimated+estimate>s.BackgroundEstimatedTokenBudget))
                    throw new InvalidOperationException("后台额度不足或处于冷却期");
            }
            var ticket=model==null?null:MemoryBudget.Reserve(purpose,model,prompt!,maxOut,now);
            if(background)
            {
                b.Attempts++;b.Estimated+=chars+maxOut;
                if(!AtomicJson.Save(path,b))throw new InvalidOperationException("调用账本写入失败");
            }
            File.AppendAllText(Path.Combine(Folder,"usage.log"),$"{now:o} {purpose} {chars} {maxOut}"+Environment.NewLine);
            return ticket;
        }
    }
    public static void Report(string purpose,int status,string raw)
    {
        if(Folder==null)return;
        string used="unknown";
        try
        {
            using var doc=System.Text.Json.JsonDocument.Parse(raw);
            if(doc.RootElement.TryGetProperty("usageMetadata",out var usageMeta) &&
                usageMeta.TryGetProperty("totalTokenCount",out var totalGem))
                used=totalGem.GetInt32().ToString();
            else if(doc.RootElement.TryGetProperty("usage",out var usageOpenAi) &&
                usageOpenAi.TryGetProperty("total_tokens",out var totalOai))
                used=totalOai.GetInt32().ToString();
        }
        catch(Exception){}
        try{lock(Gate)File.AppendAllText(Path.Combine(Folder,"usage.log"),$"{DateTimeOffset.Now:o} {purpose} HTTP={status} actualTokens={used}"+Environment.NewLine);}
        catch(IOException){}
    }
    public static void Cooldown(TimeSpan? delay)
    {
        if(Folder==null)return;
        lock(Gate)
        {
            var path=Path.Combine(Folder,"usage.json");
            var b=AtomicJson.Load<RequestBudget>(path)??new();
            b.RetryAt=DateTimeOffset.Now+(delay??TimeSpan.FromMinutes(15));
            AtomicJson.Save(path,b);
        }
    }
}
