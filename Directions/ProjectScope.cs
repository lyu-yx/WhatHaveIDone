using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace WhatHaveIDone;

internal static class ProjectScope
{
    internal static string? DirectoryKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)) return null;
        try
        {
            var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            if (path.Length<=3 || path.Contains(@"\scratch-workspaces\",StringComparison.OrdinalIgnoreCase) ||
                path.Contains(@"\.gemini\antigravity\brain\",StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\?\",StringComparison.Ordinal) ||
                path.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase))
                return null;
            return path;
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){return null;}
    }

    internal static bool RefreshRoots(Workspace w,IEnumerable<SessionRecord> sessions)
    {
        // Antigravity workspace is inferred from message text in SessionReader, never authoritative.
        var bySession=sessions.Where(s=>s.Source is "Codex" or "Claude Code" or "Claude · Cage")
            .Where(s=>!s.IsIndexOnly).ToLookup(s=>s.Id,StringComparer.OrdinalIgnoreCase);
        bool changed=false;
        foreach(var d in w.Directions.Where(d=>!d.Dormant && d.LinkedTopicId!=null))
        {
            var roots=d.Sessions.SelectMany(id=>bySession[id]).Select(s=>DirectoryKey(s.WorkingDirectory))
                .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var known=new Dictionary<string,string>();
            foreach(var id in d.Sessions)
            {
                var paths=bySession[id].Select(s=>DirectoryKey(s.WorkingDirectory)).OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                if(paths.Length==1)known[id]=paths[0];
            }
            if(d.WorkspaceRoots.SetEquals(roots)&&known.Count==d.SessionRoots.Count&&
                known.All(pair=>d.SessionRoots.GetValueOrDefault(pair.Key)==pair.Value))continue;
            d.SessionRoots=known;
            d.WorkspaceRoots=roots;
            changed=true;
        }
        // A project discovered before the first topic should follow that topic when it arrives.
        foreach(var native in w.Directions.Where(d=>d.NativeRoot!=null).ToArray())
        {
            var owners=w.Directions.Where(d=>d.LinkedTopicId!=null && !d.Dormant &&
                d.WorkspaceRoots.Contains(native.NativeRoot!,StringComparer.OrdinalIgnoreCase)).ToArray();
            if(w.SeparateProjects.Contains(native.Id)||w.ProjectParents.ContainsKey(native.Id)||
                w.ProjectParents.ContainsValue(native.Id)||w.ProjectDomains.ContainsKey(native.Id))continue;
            if(owners.Length!=1 || native.Items.Count>0 || native.Materials.Count>0 ||
               w.Notes.Any(n=>n.DirectionId==native.Id) || w.Pending.Any(p=>p.DirectionId==native.Id))continue;
            var owner=owners[0];
            for(int i=0;i<w.Facts.Count;i++)
                if(w.Facts[i].DirectionId==native.Id)w.Facts[i]=w.Facts[i] with {DirectionId=owner.Id};
            owner.Revision++;
            w.Directions.Remove(native);
            changed=true;
        }
        return changed;
    }

    internal static Direction[] Resolve(Workspace w,string? cwd,string? project,string? id)
    {
        var pool=w.Directions.Where(d=>!d.Dormant).ToArray();
        if(string.IsNullOrWhiteSpace(cwd)&&string.IsNullOrWhiteSpace(project)&&string.IsNullOrWhiteSpace(id))return [];
        if(!string.IsNullOrWhiteSpace(project) && Path.IsPathFullyQualified(project))
        {
            if(!string.IsNullOrWhiteSpace(cwd) && !string.Equals(DirectoryKey(project),DirectoryKey(cwd),StringComparison.OrdinalIgnoreCase))return [];
            cwd=project;
            project=null;
        }
        if(!string.IsNullOrWhiteSpace(cwd))
        {
            var key=DirectoryKey(cwd);
            if(key==null)return [];
            var matches=pool.SelectMany(d=>d.WorkspaceRoots.Select(DirectoryKey).OfType<string>()
                .Where(root=>root.Equals(key,StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                .Select(root=>(d,root.Length))).ToArray();
            if(matches.Length==0)return [];
            int longest=matches.Max(m=>m.Length);
            pool=matches.Where(m=>m.Length==longest).Select(m=>m.d).Distinct().ToArray();
        }
        if(!string.IsNullOrWhiteSpace(id))pool=pool.Where(d=>d.Id==id).ToArray();
        if(!string.IsNullOrWhiteSpace(project))
            pool=pool.Where(d=>d.Name.Equals(project,StringComparison.OrdinalIgnoreCase) ||
                d.Projects.Contains(project,StringComparer.OrdinalIgnoreCase)).ToArray();
        return pool;
    }

    internal static HashSet<string> ScopedSessions(Workspace w,Direction d,string? cwd)
    {
        var ids=UniqueSessions(w,d);
        if(ProjectGroups.CanIncludeTimeline(w,d,cwd))return ids;
        var root=ProjectGroups.RootFor(d,cwd);
        if(root==null)return [];
        ids.RemoveWhere(id=>!string.Equals(root,d.SessionRoots.GetValueOrDefault(id),StringComparison.OrdinalIgnoreCase));
        return ids;
    }

    internal static HashSet<string> UniqueSessions(Workspace w,Direction d)
    {
        var ids=d.Sessions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var other in w.Directions.Where(other=>other.Id!=d.Id))ids.ExceptWith(other.Sessions);
        return ids;
    }
}
