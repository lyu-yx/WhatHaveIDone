using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WhatHaveIDone;

// Each writer owns one snapshot. Peer files never directly mutate MemoryV5.
internal sealed record ExchangeItem(string Title,string Rule);
internal sealed record PeerSnapshot(int Schema,string Device,ExchangeItem[] Items);
internal sealed record ReviewItem(string Source,ExchangeItem Incoming,string? Local,string Key,string? Direction=null,string[]? Evidence=null);
internal static class MemoryExchange
{
    internal static string Config(string folder)=>Path.Combine(folder,"exchange-folder.txt");
    internal static string Clean(string value)=>DisclosureFilter.Clean(value).Trim();
    internal static bool Valid(ExchangeItem item)=>item is {Title.Length:>=2 and <=100,Rule.Length:>=4 and <=2400}
        && !item.Title.Contains('\n') && !item.Rule.Contains("WHATHAVEIDONE:",StringComparison.OrdinalIgnoreCase)
        && Clean(item.Title)==item.Title && Clean(item.Rule)==item.Rule;

    internal static PeerSnapshot Export(Workspace w,string device)=>new(1,device,w.Preferences
        .Where(p=>p.Visible && p.State==PreferenceState.Active && p.OriginKey==null && !p.Source.StartsWith("同步 / "))
        .Select(p=>new ExchangeItem(Clean(p.Title),Clean(AutoMemory.SharedRule(p))))
        .Where(Valid).Distinct().Take(200).ToArray());

    internal static PeerSnapshot[] Sync(string folder, Workspace w)
    {
        var inbox=new List<PeerSnapshot>();
        var cage=Path.Combine(folder,"cage-inbox.json");
        if(File.Exists(cage) && new FileInfo(cage).Length<=2000000)
        {
            try
            {
                var packet=JsonSerializer.Deserialize<PeerSnapshot>(File.ReadAllBytes(cage));
                if(packet is {Schema:1,Device:"Cage",Items.Length:<=200})inbox.Add(packet);
            }
            catch(JsonException){}
        }
        if(!File.Exists(Config(folder)))return inbox.ToArray();
        var directory=File.ReadAllText(Config(folder)).Trim();
        if(!Path.IsPathFullyQualified(directory)||!Directory.Exists(directory))throw new IOException("同步目录离线");
        string idFile=Path.Combine(folder,"exchange-id.txt");
        if(!File.Exists(idFile))File.WriteAllText(idFile,Guid.NewGuid().ToString("N"));
        string id=Guid.ParseExact(File.ReadAllText(idFile),"N").ToString("N");
        string path=Path.Combine(directory,"whid-"+id+".json");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(Export(w,id));
        if(!File.Exists(path)||new FileInfo(path).Length!=bytes.Length||!File.ReadAllBytes(path).SequenceEqual(bytes))
        {
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllBytes(tmp,bytes);
            File.Move(tmp,path,true);
        }
        foreach(var file in Directory.EnumerateFiles(directory,"whid-*.json").Take(64))
        {
            var info=new FileInfo(file);
            if(file.Equals(path,StringComparison.OrdinalIgnoreCase)||info.Length>2000000||info.LinkTarget!=null)continue;
            try
            {
                var packet=JsonSerializer.Deserialize<PeerSnapshot>(File.ReadAllBytes(file));
                if(packet is {Schema:1,Items.Length:<=200} && Guid.TryParseExact(packet.Device,"N",out _) &&
                    info.Name=="whid-"+packet.Device+".json")inbox.Add(packet);
            }
            catch(JsonException){}
        }
        return inbox.ToArray();
    }

    internal static IEnumerable<ReviewItem> Review(Workspace w,IEnumerable<PeerSnapshot> peers)
    {
        foreach(var peer in peers)
        foreach(var entry in peer.Items.Where(Valid).Distinct())
        {
            var local=w.Preferences.Where(p=>string.Equals(p.Title.Trim(),entry.Title,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(local.Any(p=>!p.Visible || p.Rule==entry.Rule)||local.Length>1)continue;
            var key="peer:"+EvidenceIndex.Hash(JsonSerializer.Serialize(new {peer.Device,entry,prior=local.FirstOrDefault()?.Rule}));
            if(!w.Reviewed.Contains(key))yield return new(peer.Device,entry,local.FirstOrDefault()?.Rule,key);
        }
        foreach(var row in w.Core.OrderByDescending(x=>x.When).Take(500))
        {
            var text=row.Request.Trim();
            if(text.Length is <8 or >300 || text.Contains('\n') || text.Contains('?') || text.Contains('？') ||
                row.Sources.Any(w.Forgotten.Contains))continue;
            var kind=text.StartsWith("技术决策：")||text.StartsWith("项目决定：")?"技术决策":
                text.StartsWith("已完成：")||text.StartsWith("项目进度：")?"项目进度":null;
            if(kind==null)continue;
            var owners=w.Directions.Where(d=>!d.Dormant&&d.Sessions.Contains(row.Session)).ToArray();
            if(owners.Length!=1)continue;
            var entry=new ExchangeItem(kind,Clean(text[(text.IndexOf('：')+1)..]));
            var key="note:"+EvidenceIndex.Hash(owners[0].Id+kind+entry.Rule);
            if(Valid(entry)&&!w.Reviewed.Contains(key))
                yield return new(row.Agent+" · "+owners[0].Name,entry,null,key,owners[0].Id,row.Sources);
        }
    }

    internal static bool Decide(MemoryDocument doc, ReviewItem review,bool accept)
    {
        var w=doc.Work;
        if(w.Reviewed.Contains(review.Key)||!Valid(review.Incoming))return false;
        if(accept)
        {
            if(review.Direction!=null)
            {
                if(!Review(w,[]).Any(x=>x.Key==review.Key))return false;
                w.Notes.Add(new(Guid.NewGuid().ToString("N"),review.Source,review.Direction,review.Incoming.Title,
                    review.Incoming.Rule,review.Evidence??[],DateTimeOffset.Now));
            }
            else
            {
                var local=w.Preferences.FirstOrDefault(p=>p.Title.Trim().Equals(review.Incoming.Title,StringComparison.OrdinalIgnoreCase));
                if(local?.Rule!=review.Local)return false;
                var result=PreferenceService.UpsertShared(doc,review.Incoming.Title,review.Incoming.Rule,local?.Category??"工作习惯",
                    "同步 / "+review.Source,local==null?"new":MemoryFocus.Revision(local));
                if(result.Preference==null)return false;
            }
        }
        w.Reviewed.Add(review.Key);
        return true;
    }
}
