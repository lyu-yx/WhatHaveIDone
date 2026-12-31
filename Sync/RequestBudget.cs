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
    public System.Collections.Generic.Dictionary<string,int> Reserved {get;set;} = new();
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
            {b.Day=now.LocalDateTime.ToString("yyyy-MM-dd");b.Attempts=b.Estimated=0;b.Reserved.Clear();}
            bool background = MemoryBudget.Background(purpose);
            if(background)
            {
                int estimate=chars+maxOut;
                if(now<b.RetryAt) throw new InvalidOperationException($"模型请求冷却到 {b.RetryAt.LocalDateTime:HH:mm}");
                if(b.Attempts>=s.DailyCallLimit) throw new InvalidOperationException("今日后台请求次数已达上限");
                if(s.BackgroundEstimatedTokenBudget>0 && (long)b.Estimated+estimate>s.BackgroundEstimatedTokenBudget)
                    throw new InvalidOperationException($"今日后台用量 {b.Estimated:N0}/{s.BackgroundEstimatedTokenBudget:N0}，不足以预留本次请求");
            }
            var ticket=model==null?null:MemoryBudget.Reserve(purpose,model,prompt!,maxOut,now);
            if(background)
            {
                b.Attempts++;b.Estimated+=chars+maxOut;
                if(ticket!=null)b.Reserved[ticket.Id]=chars+maxOut;
                if(!AtomicJson.Save(path,b))throw new InvalidOperationException("调用账本写入失败");
            }
            File.AppendAllText(Path.Combine(Folder,"usage.log"),$"{now:o} {purpose} {chars} {maxOut}"+Environment.NewLine);
            return ticket;
        }
    }
    // Keep unknown usage reserved. A late response must not spend the following day's quota.
    internal static void Reconcile(MemoryBudget.Ticket ticket, int actual)
    {
        if (!MemoryBudget.Background(ticket.Purpose)) return;
        lock (Gate)
        {
            string path = Path.Combine(Path.GetDirectoryName(ticket.Path)!, "usage.json");
            var day = AtomicJson.Load<RequestBudget>(path);
            if (day == null || day.Day != ticket.Day || !day.Reserved.Remove(ticket.Id, out int estimate)) return;
            day.Estimated = checked(Math.Max(0, day.Estimated - estimate) + actual);
            if (!AtomicJson.Save(path, day)) throw new InvalidOperationException("后台用量结算写入失败");
        }
    }

    internal static string UsageLabel(DateTimeOffset now)
    {
        if (Folder == null) return "";
        var usage = AtomicJson.Load<RequestBudget>(Path.Combine(Folder, "usage.json"));
        int used = usage?.Day == now.LocalDateTime.ToString("yyyy-MM-dd") ? usage.Estimated : 0;
        int limit = UserOptions.Current.BackgroundEstimatedTokenBudget;
        return limit > 0 ? $"今日后台用量（含预留） {used:N0} / {limit:N0}" : $"今日后台用量（含预留） {used:N0}";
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
