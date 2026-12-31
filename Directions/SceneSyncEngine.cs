using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WhatHaveIDone;

internal static class SceneSyncEngine
{
    internal static bool Sync(MemoryDocument m)
    {
        var w = m.Work;
        var changed = false;
        var projects = w.Core.ToLookup(row => row.Session, StringComparer.OrdinalIgnoreCase);
        foreach (var topic in m.Topics.Where(t=>!string.IsNullOrWhiteSpace(t.TopicId)))
        {
            if (w.DetachedTopics.Contains(topic.TopicId) ||
                w.Merges.Any(x=>x.Source.LinkedTopicId==topic.TopicId) ||
                w.Directions.Any(x=>x.LinkedTopicId==topic.TopicId)) continue;
            w.Directions.Add(new Direction { LinkedTopicId=topic.TopicId, Name=topic.Title, Progress=topic.LastActivity });
            changed=true;
        }
        foreach(var d in w.Directions.Where(x=>x.LinkedTopicId!=null))
        {
            var merged=w.Merges.FirstOrDefault(x=>x.Target==d.Id)?.Source.LinkedTopicId;
            var topics=m.Topics.Where(t=>t.TopicId==d.LinkedTopicId||t.TopicId==merged).ToList();
            if(topics.Count==0)
            {
                if(!d.Dormant){d.Dormant=true; d.Revision++; changed=true;}
                continue;
            }
            var progress=topics.Max(t=>t.LastActivity);
            var sessions=topics.SelectMany(t=>t.SessionIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keys = sessions.SelectMany(id=>projects[id])
                .Where(row=>!row.Sources.Any(w.Forgotten.Contains))
                .Select(row=>w.ProjectAliases.GetValueOrDefault(row.Project,row.Project))
                .Distinct().Order(StringComparer.Ordinal).ToList();
            if (d.Dormant || !d.Sessions.SetEquals(sessions) || !d.Projects.SequenceEqual(keys) ||
                d.Progress != progress)
            {
                d.Dormant = false;
                d.Sessions = sessions;
                d.Projects = keys;
                d.Progress = progress;
                d.Revision++;
                changed = true;
            }
        }
        return changed;
    }

    internal static bool Historical(MemoryDocument m, string session, DateTimeOffset now)
    {
        if (session == "local" || m.Topics.Any(t=>t.SessionIds.Contains(session))) return false;
        var owners = m.ArchivedTopics.Where(t=>t.SessionIds.Contains(session)).ToArray();
        return owners.Length>0 && owners.All(t=>t.ArchivedAt <= now.AddDays(-14));
    }

    internal static string Brief(MemoryDocument m, Direction d, bool local, string? cwd=null, bool includeHistory=true,
        Dictionary<string,string>? knowledge=null)
    {
        var w = m.Work;
        // Grouped cards are a projection. The physical copy remains the MCP boundary.
        var root=ProjectGroups.RootFor(d,cwd);
        bool scoped=local || ProjectGroups.CanIncludeTimeline(w,d,cwd);
        bool InScope(SceneFact f)
        {
            if (f.DirectionId != d.Id || f.EvidenceIds?.Any(w.Forgotten.Contains) == true) return false;
            if (local) return true;
            if (!f.Shared) return false;
            if (f.CopyRoot != null)
                return root != null && root.Equals(f.CopyRoot, StringComparison.OrdinalIgnoreCase);
            return scoped;
        }
        var facts=w.Facts.Where(InScope).OrderByDescending(f=>f.Locked)
            .ThenBy(f=>f.OriginKey,StringComparer.Ordinal).DistinctBy(f=>f.Text).ToArray();
        var b = new StringBuilder($"# {d.Name}\n");
        void Knowledge(string id, string value)
        {
            if (knowledge == null) b.AppendLine(value);
            else knowledge[EvidenceIndex.Hash(d.Id + "|" + id)[..16]] = DisclosureFilter.Clean(value);
        }
        foreach (var f in facts)
            Knowledge("fact:" + f.OriginKey, $"[{f.Kind} · {f.Source}] {f.Title} · {f.Text}");
        if (scoped)
        {
            var notes = w.Notes.Where(n=>n.DirectionId==d.Id && !n.Revoked && !n.Sources.Any(w.Forgotten.Contains)).ToList();
            foreach (var n in notes.Where(n=>!notes.Any(x=>x.Replaces==n.Id)).OrderByDescending(n=>n.Locked))
                Knowledge("note:" + n.Id, $"[{(n.Locked?"锁定 · ":"")}{n.Kind}] {n.Text}");
            var merged=w.Merges.FirstOrDefault(x=>x.Target==d.Id)?.Source.LinkedTopicId;
            var topics=m.Topics.Concat(m.ArchivedTopics).Where(t=>t.TopicId==d.LinkedTopicId||t.TopicId==merged);
            if (d.Goal.Length>0) b.AppendLine("目标 · "+d.Goal);
            if (d.Acceptance.Length>0) b.AppendLine("验收 · "+d.Acceptance);
            foreach (var topic in topics)
            {
                b.AppendLine(topic.ContextSummary);
                foreach (var result in topic.DoneItems.Take(5)) b.AppendLine("已完成 · "+result);
                foreach (var goal in topic.NextGoals.Take(5)) b.AppendLine("下一步 · "+goal);
            }
            foreach (var item in d.Items.Where(x=>x.State is not ("已完成" or "已放弃")))
                b.AppendLine(item.State+" · "+item.Text);
        }
        if (includeHistory)
        {
            var sessions = local ? ProjectScope.UniqueSessions(w,d) : ProjectScope.ScopedSessions(w,d,cwd);
            var recent = WorkHandoff.ForProject(w, d, cwd);
            foreach (var item in recent) b.AppendLine($"{item.Line} ({item.SessionId})");
            var older = w.Core.Where(x => sessions.Contains(x.Session) && x.Agent != "本人"
                && !recent.Any(r => r.SessionId == x.Session));
            foreach (var card in CoreDigest.SelectForBrief(w, older, limit: 3))
                b.AppendLine(CoreDigest.FormatBriefLine(card));
            foreach (var id in sessions.Order(StringComparer.Ordinal).Take(5)) b.AppendLine("会话 · " + id);
        }
        var text = DisclosureFilter.Clean(b.ToString());
        if (d.CurrentCopy!=null && facts.Any(f=>f.Path==d.CurrentCopy) &&
            (local || (root!=null && root==ProjectGroups.RootFor(d,d.CurrentCopy))))
            text += "\n当前副本 · "+GeminiClient.RedactSecrets(d.CurrentCopy);
        if(root!=null)
            foreach(var path in facts.Where(f=>f.DirectionId==d.Id && f.Path!=null && f.Path!=d.CurrentCopy)
                .Select(f=>f.Path!).Distinct(StringComparer.OrdinalIgnoreCase))
                if(ProjectGroups.RootFor(d,path)==root && ProjectScope.DirectoryKey(path)!=null)
                    text+="\n文件位置 · "+GeminiClient.RedactSecrets(path);
        return text.Trim();
    }
}
