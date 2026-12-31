using System;
using System.Linq;
using System.Collections.Generic;

namespace WhatHaveIDone;

internal sealed class Workspace
{
    public List<RetiredGoal> Retired { get; set; } = [];
    public HashSet<string> RestoredGoals { get; set; } = [];
    public Dictionary<string,Digest> Summaries { get; set; } = new();
    public Dictionary<string,Digest> Curated { get; set; } = new();
    public Dictionary<string,LocalRecap> LocalRecaps { get; set; } = [];
    public ReviewReceipt? HistoryReceipt { get; set; }
    public HashSet<string> LocalDigestIds { get; set; } = [];
    public List<Instruction> Core { get; set; } = [];
    public List<Direction> Directions { get; set; } = [];
    public List<Note> Notes { get; set; } = [];
    public List<Proposal> Pending { get; set; } = [];
    public HashSet<string> Dismissed { get; set; } = [];
    public HashSet<string> Committed { get; set; } = [];
    public HashSet<string> Reviewed { get; set; } = [];
    public List<string> Audit { get; set; } = [];
    public List<string> LastSelection { get; set; } = [];
    public DateTimeOffset LastDream { get; set; }
    public HashSet<string> PreferenceBacklog { get; set; } = [];
    public DateTimeOffset LastPreferenceDream { get; set; }
    public Dictionary<string,DateTimeOffset> DeferredReviews { get; set; } = [];
    public string? LastReviewSummary { get; set; }
    public DateTimeOffset LastConsolidation { get; set; }
    public string ConsolidationFingerprint { get; set; } = "";
    public List<RetiredSceneFact> RetiredFacts { get; set; } = [];
    public HashSet<string> Forgotten { get; set; } = [];
    public Dictionary<string,string> ProjectAliases { get; set; } = [];
    // Display groups never move source records or change directory ownership.
    public Dictionary<string,string> ProjectParents { get; set; } = [];
    public HashSet<string> SeparateProjects { get; set; } = [];
    public Dictionary<string,string> ProjectDomains { get; set; } = [];
    public Dictionary<string,HistorySlice> CodexHistory { get; set; } = [];
    public Dictionary<string,ChineseSummary> ChineseSummaries { get; set; } = [];
    public List<DirectionMerge> Merges { get; set; } = [];
    public List<UserPreference> Preferences { get; set; } = [];
    public HashSet<string> DismissedPreferences { get; set; } = [];
    public string? DistributionStatus { get; set; }
    public string? DistributionHash { get; set; }
    public HashSet<string> DetachedTopics { get; set; } = [];
    public List<PreferenceIdea> PreferenceIdeas { get; set; } = [];
    public List<SceneFact> Facts { get; set; } = [];
    public void Join(Direction source, Direction target)
    {
        bool automatic=source.LinkedTopicId!=null && target.LinkedTopicId!=null;
        if(source.Id==target.Id || (!automatic && (source.Projects.Count!=1 || !source.Projects.SequenceEqual(target.Projects)))
            || Merges.Any(x=>x.Target==source.Id||x.Target==target.Id))
            throw new InvalidOperationException("仅支持合并同项目独立方向");
        if(Pending.Any(p=>p.DirectionId==source.Id||p.DirectionId==target.Id))
            throw new InvalidOperationException("请先处理待审建议");
        target.Revision++;
        Merges.Add(new(source,target.Id,source.Items.Select(i=>i.Id).ToArray(),
            Notes.Where(n=>n.DirectionId==source.Id).Select(n=>n.Id).ToArray(),
            Facts.Where(f=>f.DirectionId==source.Id).Select(f=>f.OriginKey).ToArray()));
        for(int i=0;i<Facts.Count;i++)
            if(Facts[i].DirectionId==source.Id)Facts[i]=Facts[i] with { DirectionId=target.Id };
        target.Items.AddRange(source.Items);
        for(int i=0;i<Notes.Count;i++)
            if(Notes[i].DirectionId==source.Id)Notes[i]=Notes[i] with { DirectionId=target.Id };
        Directions.Remove(source);
        Audit.Add($"{DateTime.Now:g} · 合并方向 {source.Id} → {target.Id}");
    }
    public void Split(Direction target)
    {
        var merge=Merges.Single(x=>x.Target==target.Id);
        var original=merge.Source;
        for(int i=0;i<Facts.Count;i++)
            if(merge.Facts?.Contains(Facts[i].OriginKey)==true)
            {
                if(Facts[i].Path==target.CurrentCopy)target.CurrentCopy=null;
                Facts[i]=Facts[i] with { DirectionId=original.Id };
            }
        original.Items=target.Items.Where(x=>merge.Items.Contains(x.Id)).ToList();
        target.Items.RemoveAll(x=>merge.Items.Contains(x.Id));
        for(int i=0;i<Notes.Count;i++)
            if(merge.Notes.Contains(Notes[i].Id))Notes[i]=Notes[i] with { DirectionId=original.Id };
        target.Revision++;
        original.Revision++;
        Directions.Add(original);
        Merges.Remove(merge);
        Audit.Add($"{DateTime.Now:g} · 拆回方向 {original.Id}");
    }
    public void Forget(Note n)
    {
        if(n.Locked) throw new InvalidOperationException("请先解锁");
        var keys=n.Sources.ToHashSet();
        if(Notes.Any(x=>x.Locked && x.Sources.Any(keys.Contains)) || Preferences.Any(p=>p.Locked && p.EvidenceIds.Any(keys.Contains)))
            throw new InvalidOperationException("请先解除关联笔记的锁定");
        Forgotten.UnionWith(keys);
        Facts.RemoveAll(f=>f.EvidenceIds?.Any(keys.Contains)==true);
        PreferenceIdeas.RemoveAll(i=>i.Sources.Any(keys.Contains));
        Preferences.RemoveAll(p=>p.EvidenceIds.Any(keys.Contains));
        foreach(var x in Core.Where(x=>x.Sources.Any(keys.Contains))){Curated.Remove(x.Id);Summaries.Remove(x.Id);}
        Core.RemoveAll(x=>x.Sources.Any(keys.Contains));
        Notes.RemoveAll(x=>x.Sources.Any(keys.Contains));
        Pending.RemoveAll(x=>x.Sources.Any(keys.Contains));
        Committed.ExceptWith(keys);
        LastSelection.RemoveAll(keys.Contains);
        Directions.Single(d=>d.Id==n.DirectionId).Revision++;
        Audit.Add($"{DateTime.Now:g} · 已排除 {keys.Count} 条来源");
    }
}

internal sealed class Direction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string? LinkedTopicId { get; set; }
    public bool Dormant { get; set; }
    public HashSet<string> Sessions { get; set; } = [];
    public Dictionary<string,string> SessionRoots { get; set; } = [];
    public string? NativeRoot { get; set; }
    public HashSet<string> WorkspaceRoots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? CurrentCopy { get; set; }
    public List<string> Projects { get; set; } = [];
    public HashSet<string> Materials { get; set; } = [];
    public List<WorkItem> Items { get; set; } = [];
    public string Goal { get; set; } = "";
    public string Acceptance { get; set; } = "";
    public DateTimeOffset Progress { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Snooze { get; set; }
    public bool Paused { get; set; }
    public int Revision { get; set; }
}
internal sealed class WorkItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public string State { get; set; } = "可以继续";
    public string Project { get; set; } = "";
    public bool Pinned { get; set; }
    public DateTime? Due { get; set; }
    public int Unblocks { get; set; }
    public DateTimeOffset Snooze { get; set; }
}
internal sealed record Note(string Id,string Project,string DirectionId,string Kind,string Text,
    string[] Sources,DateTimeOffset Created,bool Locked=false,string? Replaces=null,bool Revoked=false,string? Reason=null);
internal sealed record Proposal(string Project,string DirectionId,int Revision,string Kind,string Text,
    string[] Sources,string Reason,string? Replaces=null)
{
    public string Key => EvidenceIndex.Hash(System.Text.Json.JsonSerializer.Serialize(
        new {Project, DirectionId, Kind, Text, Ids=Sources.Order().ToArray(), Replaces}));
}

internal sealed record DirectionMerge(Direction Source,string Target,string[] Items,string[] Notes,string[]? Facts=null);

internal sealed class UserPreference
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Category { get; set; } = "工作习惯"; // 工作习惯 | 编码风格 | 工具与算力 | 沟通偏好
    public string Title { get; set; } = "";
    public string Rule { get; set; } = "";
    public string Source { get; set; } = "本人"; // 本人 | Claude Code | Codex | Antigravity | 自动归纳
    public PreferenceState State { get; set; }
    public string ReviewReason { get; set; } = "";
    public string? OriginKey { get; set; }
    public string? OriginHash { get; set; }
    public string? OriginFile { get; set; }
    public RuleVersion[] Versions { get; set; } = [];
    public string[] EvidenceIds { get; set; } = [];
    public string? ReviewedHash { get; set; }
    public bool WasEnabled { get; set; } = true;
    public bool IgnoreMissing { get; set; }
    public bool Shared { get; set; } = true;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Visible => Shared && Enabled && State != PreferenceState.Retired &&
        !string.IsNullOrWhiteSpace(Title) && !string.IsNullOrWhiteSpace(Rule);
    public bool Enabled { get; set; } = true;
    public bool Locked { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

internal enum PreferenceState { Active, ExitCandidate, Retired }

internal sealed record SceneFact(string OriginKey, string Hash, string DirectionId,
    string Kind, string Title, string Text, string Source, string? Path = null, bool Shared = true, bool Locked = false, string? CopyRoot = null, string[]? EvidenceIds = null, RuleVersion[]? Versions = null);

internal sealed record RetiredSceneFact(SceneFact Fact, string Reason, DateTimeOffset RetiredAt);
