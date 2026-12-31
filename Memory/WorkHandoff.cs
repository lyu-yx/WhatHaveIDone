using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

// A projection over V5 evidence. No second copy of prompts or mutable summary database.
internal sealed record WorkHandoff(string SessionId, string Agent, DateTimeOffset At,
    string Title, string Result, string Origin, string State)
{
    public string? RawSessionId { get; init; }
    public string[] EvidenceIds { get; init; } = [];
    public string? EventKind { get; init; }
    public string? TaskId { get; init; }

    public static WorkHandoff? From(Workspace work, Instruction row)
    {
        if (!Milestone.Authored(row.Request) || row.Agent == "本人" || row.Sources.Length == 0 || row.Sources.Any(work.Forgotten.Contains))
            return null;
        var milestone = Milestone.Detect(row);
        if (milestone is { Role:"user", Kind:"返工" or "撤回" or "验收" or "决策" } && !work.Curated.ContainsKey(row.Id))
            return new(row.Session,row.Agent,milestone.At,Milestone.Brief(milestone.Basis,48),
                Milestone.Brief(milestone.Basis,180),"用户反馈",milestone.State)
                { RawSessionId=row.RawSessionId, EvidenceIds=row.Sources, EventKind=milestone.Kind };
        var digest = work.Curated.GetValueOrDefault(row.Id) ?? work.Summaries.GetValueOrDefault(row.Id)
            ?? CoreDigest.Report(row) ?? CoreDigest.Local(row, null);
        if (digest == null || string.IsNullOrWhiteSpace(digest.Conclusion)) return null;

        string Compact(string raw, int limit)
        {
            var text = Regex.Replace(DisclosureFilter.Clean(raw), @"\s+", " ").Trim();
            if (text.Length <= limit) return text;
            return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)] + "…";
        }
        var result = Milestone.Brief(string.Join(" · ", new[] { digest.Conclusion, digest.Basis }
            .Where(s => !string.IsNullOrWhiteSpace(s))), 200);
        var state = row.State.Contains("核实") || Regex.IsMatch(result,
            "待核实|未通过|未完成|尚未|失败|阻塞|未验证|未测试|blocked|failed|not tested", RegexOptions.IgnoreCase)
            ? "待核实" : digest.Origin;
        return new(row.Session, row.Agent, row.ReplyAt ?? row.When, Compact(digest.Title, 48),
            result, digest.Origin, state)
            { RawSessionId=row.RawSessionId, EvidenceIds=row.Sources, EventKind=milestone?.Kind };
    }

    public static IEnumerable<WorkHandoff> Latest(Workspace work, IEnumerable<Instruction> rows)
    {
        // Select the current turn before extracting a result. Never resurrect a superseded answer.
        return rows.GroupBy(x => x.Session, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.MaxBy(x => x.When)!)
            .OrderByDescending(x => x.ReplyAt ?? x.When).ThenBy(x => x.Session, StringComparer.Ordinal)
            .Select(row => From(work, row)).OfType<WorkHandoff>();
    }

    // Keep the catalog, recent reports and transcript lookup on the same side of the scope boundary.
    public static HashSet<string> SessionIds(Workspace work, Direction project, string? cwd)
    {
        var sessions = ProjectScope.ScopedSessions(work, project, cwd);
        var root = ProjectGroups.RootFor(project, cwd);
        if (root == null || ProjectScope.Resolve(work, root, null, null) is not [var match] || match.Id != project.Id)
            return sessions;

        // Before a topic is assigned only the exact native directory is trustworthy.
        // Antigravity derives its path from prose and must wait for a confirmed association.
        var key = EvidenceIndex.DirectoryHash(root);
        var owned = work.Directions.SelectMany(d => d.Sessions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unassigned = work.Core.Where(row => row.Project == key && row.Agent is "Codex" or "Claude Code"
            && !owned.Contains(row.Session) && !row.Sources.Any(work.Forgotten.Contains));
        sessions.UnionWith(unassigned.Select(row => row.Session));
        return sessions;
    }

    public static WorkHandoff[] ForProject(Workspace work, Direction project, string? cwd,
        string? exclude = null, int limit = 5, string? agent = null)
    {
        var sessions = SessionIds(work, project, cwd);
        if (exclude != null) sessions.Remove(exclude);
        var reports = Latest(work, work.Core.Where(row => sessions.Contains(row.Session)));
        if (!string.IsNullOrWhiteSpace(agent))
            reports = reports.Where(item => item.Agent.Contains(agent, StringComparison.OrdinalIgnoreCase));
        return reports.Take(Math.Clamp(limit, 1, 100)).Select(r=>r with
            { TaskId=TaskKey(project,r.SessionId) }).ToArray();
    }

    internal static string TaskKey(Direction project,string session) => !project.Sessions.Contains(session)
        ? "session:"+session : project.LinkedTopicId is { } topic ? "topic:"+topic : "direction:"+project.Id;

    [System.Text.Json.Serialization.JsonIgnore]
    public string Line => $"交接 · {Agent} · {SessionId}"+(RawSessionId==null?"":$" · 原生 {RawSessionId}")+
        (TaskId==null?"":$" · {TaskId}")+$" · {At.LocalDateTime:MM-dd HH:mm} · {State} · {Title} · {Result}";
}
