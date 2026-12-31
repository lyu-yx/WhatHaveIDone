using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace WhatHaveIDone;

// Requests are charged to the local calendar month in which they start.
// Reservations remain charged if a response or its usage metadata is missing.
internal static class MemoryBudget
{
    internal sealed record Ticket(string Path,string Id,string Model,string Purpose,string Day,decimal Reserved);
    private sealed record Entry(string Id,string Model,string Purpose,string Day,decimal Cost,bool Final,int Input,int Output,int Status);
    private static readonly object Gate=new();
    private static string Month(DateTimeOffset now)=>now.LocalDateTime.ToString("yyyy-MM",CultureInfo.InvariantCulture);
    private static string Day(DateTimeOffset now)=>now.LocalDateTime.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    internal static bool Background(string purpose) => purpose is "auto" or "background-dream" or "preference-dream";
    private static (decimal Input,decimal Output) Rates(string model)=>model switch
    {
        "gemini-4-hydrogen" => (1.50m,7.50m),
        "gemini-4-neon" => (3m,15m),
        "gemini-3.5-flash-lite" => (0.30m,2.50m),
        _ when model.StartsWith("openai-local:",StringComparison.Ordinal) => (0m,0m),
        _ when model.StartsWith("openai:",StringComparison.Ordinal) => (0.15m,0.60m),
        _=>throw new InvalidOperationException("未知的模型单价，已停止记忆请求")
    };
    internal static decimal Price(string model,int input,int output)
    {
        var p=Rates(model);
        return (p.Input*input+p.Output*output)/1000000m;
    }
    internal sealed record Totals(decimal Limit,decimal Legacy,decimal All,decimal Auto,decimal Today,decimal AutoToday,decimal Pending)
    {
        public decimal Balance=>Math.Max(0,Limit-Legacy-All);
        public decimal AutoBalance=>Math.Max(0,Math.Min(Balance,Limit*0.75m-Legacy-Auto));
        public decimal AutoRoom(DateTimeOffset at)
        {
            var d=at.LocalDateTime;
            int days=DateTime.DaysInMonth(d.Year,d.Month)-d.Day+1;
            return Math.Max(0,(AutoBalance+AutoToday)/days-AutoToday);
        }
    }
    private static string FileName(string folder,DateTimeOffset at)=>Path.Combine(folder,"memory-cost-"+Month(at)+".jsonl");
    internal static Totals Read(string folder,DateTimeOffset at)
    {
        lock(Gate)
        {
            try
            {
                var all=new System.Collections.Generic.Dictionary<string,Entry>();
                var path=FileName(folder,at);
                if(File.Exists(path))
                foreach(string line in File.ReadLines(path))
                {
                    var row=JsonSerializer.Deserialize<Entry>(line)??throw new InvalidDataException();
                    if(row.Cost<0 || string.IsNullOrEmpty(row.Id) || string.IsNullOrEmpty(row.Model) ||
                        string.IsNullOrEmpty(row.Purpose) || !row.Day.StartsWith(Month(at),StringComparison.Ordinal) ||
                        (row.Final ? !all.TryGetValue(row.Id,out var old)||old.Final||old.Model!=row.Model||old.Purpose!=row.Purpose
                                   : all.ContainsKey(row.Id)))throw new InvalidDataException();
                    all[row.Id]=row;
                }
                var values=all.Values;
                var today=values.Where(e=>e.Day==Day(at)).ToArray();
                var legacyPath=Path.Combine(folder,"opening-"+Month(at)+".json");
                decimal legacy=File.Exists(legacyPath)?JsonSerializer.Deserialize<decimal>(File.ReadAllBytes(legacyPath)):0;
                if(legacy<0)throw new InvalidDataException();
                return new(Math.Clamp(UserOptions.Current.MemoryMonthlyUsd,5m,10m),legacy,
                    values.Sum(e=>e.Cost),values.Where(e=>Background(e.Purpose)).Sum(e=>e.Cost),
                    today.Sum(e=>e.Cost),today.Where(e=>Background(e.Purpose)).Sum(e=>e.Cost),
                    values.Where(e=>!e.Final).Sum(e=>e.Cost));
            }
            catch(Exception ex){throw new InvalidOperationException("费用记录异常，记忆请求已暂停",ex);}
        }
    }
    private static void Write(string path,Entry e)
    {
        try
        {
            var bytes=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e)+"\n");
            using var stream=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read);
            stream.Write(bytes);stream.Flush(true);
        }
        catch(Exception ex){throw new InvalidOperationException("费用记录写入失败，已停止请求",ex);}
    }
    public static Ticket? Reserve(string purpose,string model,string prompt,int maxOut,DateTimeOffset at)
    {
        var folder=RequestBudget.Folder??throw new InvalidOperationException("缺少记忆费用目录");
        lock(Gate)
        {
            var b=Read(folder,at);
            var cost=Price(model,checked(Encoding.UTF8.GetByteCount(prompt)+256),maxOut);
            if(cost>b.Balance)throw new InvalidOperationException("本月记忆预算不足，本地记忆仍可用");
            if(Background(purpose)&&cost>b.AutoRoom(at))
                throw new InvalidOperationException("今日后台预算不足，手动操作可用剩余月预算");
            var ticket=new Ticket(FileName(folder,at),Guid.NewGuid().ToString("N"),model,purpose,Day(at),cost);
            Write(ticket.Path,new(ticket.Id,model,purpose,ticket.Day,cost,false,0,0,0));
            return ticket;
        }
    }
    public static void Settle(Ticket? ticket,int status,string raw)
    {
        if(ticket==null)return;
        if(status is 400 or 422 && ticket.Model.StartsWith("openai",StringComparison.Ordinal))
        {
            lock(Gate)Write(ticket.Path,new(ticket.Id,ticket.Model,ticket.Purpose,ticket.Day,0m,true,0,0,status));
            RequestBudget.Reconcile(ticket, 0);
            return;
        }
        int total=0,input=0;
        try
        {
            using var doc=JsonDocument.Parse(raw);
            if(doc.RootElement.TryGetProperty("usageMetadata",out var meta))
            {
                total=meta.GetProperty("totalTokenCount").GetInt32();
                input=meta.TryGetProperty("promptTokenCount",out var p)?p.GetInt32():0;
            }
            else if(doc.RootElement.TryGetProperty("usage",out var usage))
            {
                input=usage.TryGetProperty("prompt_tokens",out var p)?p.GetInt32():0;
                if(usage.TryGetProperty("total_tokens",out var t)) total=t.GetInt32();
                else if(usage.TryGetProperty("completion_tokens",out var c)) total=input+c.GetInt32();
            }
            if(total<=0||input<0||input>total)return;
        }
        catch(Exception){return;}
        // total includes thoughts. Unknown input split is priced at the higher output rate.
        lock(Gate)Write(ticket.Path,new(ticket.Id,ticket.Model,ticket.Purpose,ticket.Day,
            Price(ticket.Model,input,total-input),true,input,total-input,status));
        RequestBudget.Reconcile(ticket, total);
    }
    public static string Label(bool detail=false)
    {
        if(RequestBudget.Folder is not {} folder)return "";
        try
        {
            var now=DateTimeOffset.Now;
            var t=Read(folder,now);
            string s=$"记忆预算 · 本月剩余 \u0024{t.Balance:F2} / \u0024{t.Limit:F2}";
            if(!detail)return s;
            return s+$"\n今日计入 \u0024{t.Today:F3} · 本月新版计入 \u0024{t.All:F3}（含未结算预留 \u0024{t.Pending:F3}）"+
                $"\n旧版费用预留 \u0024{t.Legacy:F2} · 今日后台可用 \u0024{t.AutoRoom(now):F3}"+
                "\n自然月，按公开价估算。含手动、自动、命令行及 Dreaming。含模型导图，兼容接口按统一估价。";
        }
        catch(Exception){return "费用记录异常，记忆请求暂停";}
    }
}
