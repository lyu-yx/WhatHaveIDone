using System;
using System.Collections.Generic;
using System.Linq;
namespace WhatHaveIDone;
internal static class ChangeValidator
{
    public static bool Valid(Workspace w,Proposal p,IEnumerable<Hit> hits)
    {
        var d=w.Directions.FirstOrDefault(x=>x.Id==p.DirectionId);
        if(d==null||!d.Projects.Contains(p.Project)||d.Revision!=p.Revision||string.IsNullOrWhiteSpace(p.Text)
            ||p.Text.Length>1200||p.Sources is not {Length:>0}||w.Dismissed.Contains(p.Key))return false;
        if(p.Replaces!=null && !w.Notes.Any(n=>n.Id==p.Replaces && !n.Revoked && !n.Locked &&
            n.DirectionId==p.DirectionId && n.Project==p.Project && !w.Notes.Any(x=>x.Replaces==n.Id&&!x.Revoked))) return false;
        var pool=hits.Where(h=>h.Source.Project==p.Project && (d.LinkedTopicId==null || d.Sessions.Contains(h.Source.Session))).ToLookup(h=>h.Entry.Id);
        return p.Sources.All(id=>pool[id].Any(h=>h.Verified()));
    }
    public static void Apply(Workspace w,Proposal p,IEnumerable<Hit> hits)
    {
        if(!Valid(w,p,hits)) throw new InvalidOperationException("来源或版本已发生变化，请重新核实。");
        w.Notes.Add(new(Guid.NewGuid().ToString("N"),p.Project,p.DirectionId,p.Kind,p.Text,p.Sources,
            DateTimeOffset.Now,false,p.Replaces,false,p.Reason));
        w.Committed.UnionWith(p.Sources);
        w.Dismissed.Add(p.Key);
        w.Pending.Remove(p);
        var direction=w.Directions.Single(d=>d.Id==p.DirectionId);
        direction.Revision++;
        for(int i=0;i<w.Pending.Count;i++)
        {
            var other=w.Pending[i];
            if(other.DirectionId==p.DirectionId && other.Revision==p.Revision && other.Replaces==null)
                w.Pending[i]=other with {Revision=direction.Revision};
        }
        w.Audit.Add($"{DateTime.Now:g} · 采纳 {p.Kind} · {p.DirectionId}");
    }
    public static bool Undo(Workspace w,Note n)
    {
        int index=w.Notes.IndexOf(n);
        if(index<0 || n.Locked||n.Revoked||w.Notes.Any(x=>!x.Revoked&&x.Replaces==n.Id))return false;
        w.Notes[index]=n with {Revoked=true};
        w.Directions.Single(d=>d.Id==n.DirectionId).Revision++;
        w.Audit.Add($"{DateTime.Now:g} · 撤销 {n.Id}");
        return true;
    }
}
