using System;
using System.Collections.Generic;
using System.Linq;

namespace WhatHaveIDone;

// Topics own tasks. Unassigned conversations stay separate until the owner is known.
internal sealed record TaskMap(string Id, string Title, DateTimeOffset Activity, HashSet<string> Sessions,
    TopicThread? Topic = null, Direction? Direction = null)
{
    public static List<TaskMap> Choices(MemoryDocument doc, IReadOnlyList<SessionRecord> sessions)
    {
        var choices = new List<TaskMap>();
        var work = doc.Work;
        var owners = doc.Topics.Concat(doc.ArchivedTopics)
            .SelectMany(t => t.SessionIds.Distinct().Select(id => (id, t.TopicId)))
            .ToLookup(x => x.id, x => x.TopicId);
        var times = sessions.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.Max(s => s.LastActivity));
        foreach (var topic in doc.Topics)
        {
            var ids = topic.SessionIds.Where(id => owners[id].Count() == 1).ToHashSet();
            var activity = ids.Select(id => times.GetValueOrDefault(id)).Append(topic.LastActivity).Max();
            choices.Add(new("topic:" + topic.TopicId, topic.Title, activity, ids, topic));
        }
        foreach (var d in work.Directions.Where(d => !d.Paused && !d.Dormant && d.LinkedTopicId == null
            && (d.Items.Count > 0 || d.Goal.Length > 0 || d.Sessions.Count > 0)))
        {
            var ids = ProjectScope.UniqueSessions(work, d);
            ids.RemoveWhere(owners.Contains);
            choices.Add(new("direction:" + d.Id, d.Name, d.Progress, ids, Direction: d));
        }
        var assigned = choices.SelectMany(c => c.Sessions).ToHashSet();
        foreach (var session in sessions.Where(s => !s.IsIndexOnly && !assigned.Contains(s.Id)))
            choices.Add(new("session:" + session.Id, session.Title, session.LastActivity, [session.Id]));

        return choices.OrderByDescending(c => c.Activity).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    public static string ForSession(MemoryDocument doc, SessionRecord session) =>
        Choices(doc, [session]).First(t => t.Sessions.Contains(session.Id)).Id;

    private static string Label(string text, int length)
    {
        var value = DisclosureFilter.Clean(text).ReplaceLineEndings(" ").Trim();
        if (value.Length <= length) return value;
        return value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)] + "…";
    }

    public MindMapSheet Build(Workspace work, int turnLimit = 6)
    {
        MindMapNode Node(string key, string text, int length = 24) =>
            new() { Id = Id + "/" + key, Label = Label(text, length), Note = DisclosureFilter.Clean(text) };

        var root = Node("root", Title, 18);
        root.Note = DisclosureFilter.Clean(Topic?.ContextSummary ?? Direction?.Goal ?? Title);
        var turns = work.Core.Where(r => Sessions.Contains(r.Session) && !r.Sources.Any(work.Forgotten.Contains))
            .OrderByDescending(r => r.When).Take(turnLimit).Reverse();
        foreach (var row in turns)
        {
            var request = Node("request:" + row.Id, row.Request, 22);
            var report = WorkHandoff.From(work, row);
            var answer = report?.Result ?? (row.Outcome.Length == 0 ? "等待回复" : row.Outcome);
            var reply = Node("answer:" + row.Id, answer, 34);
            reply.Agent = row.Agent;
            reply.Note = $"{row.Agent} · {row.Session} · {row.When.LocalDateTime:MM-dd HH:mm}\n{reply.Note}";
            request.Children.Add(reply);
            root.Children.Add(request);
        }

        void AddGroup(string key, string title, IEnumerable<string> items, bool done)
        {
            var branch = Node(key, title);
            foreach (var text in items.Distinct().Take(6))
            {
                var item = Node(key + ":" + EvidenceIndex.Hash(text), text);
                item.IsChecked = done;
                branch.Children.Add(item);
            }
            if (branch.Children.Count > 0) root.Children.Add(branch);
        }
        if (Topic != null)
        {
            AddGroup("done", "已完成", Topic.DoneItems, true);
            AddGroup("next", "下一步", Topic.NextGoals, false);
        }
        if (Direction != null)
        {
            var items = Direction.Items.Where(i => i.State != "已放弃").ToArray();
            AddGroup("done", "已完成", items.Where(i => i.State == "已完成").Select(i => i.Text), true);
            AddGroup("next", "下一步", items.Where(i => i.State != "已完成").Select(i => i.Text), false);
        }
        if (root.Children.Count == 0) root.Children.Add(Node("empty", "等待新的指令与回复"));
        return new MindMapSheet { Id = Id, Title = Title, Root = root, UpdatedAt = Activity };
    }
}
