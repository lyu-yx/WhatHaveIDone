using System;
using System.Collections.Generic;
using System.Linq;
namespace WhatHaveIDone;
internal static class DirectionEngine
{
    public sealed record ActionRow(Direction Direction,WorkItem Item,string Why);
    public static ActionRow[] Rank(Workspace w,DateTimeOffset now)
    {
        var ranked=w.Directions.Where(d=>!d.Paused && d.Snooze<=now)
            .SelectMany(d=>d.Items.Where(i=>i.State!="已完成" && i.State!="已放弃" && i.Snooze<=now)
            .Select(i=>new ActionRow(d,i,i.Pinned?"用户置顶":i.Due<=now.LocalDateTime.AddHours(48)?"即将到期":
                i.Unblocks>0?$"解除 {i.Unblocks} 项阻塞":i.State)))
            .OrderByDescending(x=>x.Item.Pinned)
            .ThenByDescending(x=>x.Item.Due<=now.LocalDateTime.AddHours(48))
            .ThenByDescending(x=>x.Item.Unblocks).ThenByDescending(x=>x.Item.State=="需要核实")
            .ThenBy(x=>x.Direction.Progress).ThenBy(x=>x.Item.Id,StringComparer.Ordinal).ToList();
        var seen=new HashSet<string>();
        var first=ranked.Where(x=>seen.Add(x.Direction.Id)||x.Item.Pinned||x.Item.Due<=now.LocalDateTime.AddHours(48)).ToList();
        return first.Concat(ranked.Except(first)).Take(3).ToArray();
    }
    public static bool Review(Direction d,IEnumerable<Hit> hits,DateTimeOffset now)=>
        !d.Paused && d.Snooze<=now && d.Goal.Length>0 && now-d.Progress>=TimeSpan.FromDays(7)
        && hits.Where(x=>x.Entry.Time>now.AddDays(-7)).Select(x=>x.Entry.Time.LocalDateTime.Date).Distinct().Take(3).Count()==3;
}
