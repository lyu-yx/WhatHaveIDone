using System;
using System.Linq;
using System.Text.Json;

namespace WhatHaveIDone;

internal enum RuleKind { Personal, Fact, Note }
internal sealed record RuleRef(RuleKind Kind, string Id);

// Apply only to a copy. A tombstone prevents a source re-scan from undoing the user's decision.
internal static class RuleEditor
{
    public const string Personal = "";
    private static string Stamp(Workspace w) => EvidenceIndex.Hash(JsonSerializer.Serialize(new
    {
        w.Preferences, w.Facts, w.RetiredFacts, w.Notes, w.Forgotten
    }));

    // A null destination removes the rule. An empty destination promotes it to personal scope.
    public static Func<Workspace,bool>? Apply(Workspace w, RuleRef key, string? destination)
    {
        var personal = key.Kind == RuleKind.Personal ? w.Preferences.FirstOrDefault(p=>p.Id==key.Id &&
            p.Enabled && !p.Locked && p.State!=PreferenceState.Retired) : null;
        var fact = key.Kind == RuleKind.Fact ? w.Facts.FirstOrDefault(f=>f.OriginKey==key.Id && !f.Locked) : null;
        var note = key.Kind == RuleKind.Note ? w.Notes.FirstOrDefault(n=>n.Id==key.Id && !n.Revoked && !n.Locked) : null;
        if (personal == null && fact == null && note == null) return null;

        string owner = fact?.DirectionId ?? note?.DirectionId ?? Personal;
        if (destination == owner) return null;
        string title = personal?.Title ?? fact?.Title ?? note!.Kind;
        string text = personal?.Rule ?? fact?.Text ?? note!.Text;
        var sources = personal?.EvidenceIds ?? fact?.EvidenceIds ?? note?.Sources ?? [];
        if (sources.Any(w.Forgotten.Contains)) return null;
        bool shared = personal?.Shared ?? fact?.Shared ?? true;
        var target = w.Directions.FirstOrDefault(d => d.Id == destination && !d.Dormant);
        if (destination == Personal)
        {
            if (!shared || fact?.Path != null || w.Preferences.Any(p => p.Enabled &&
                (p.Title.Equals(title,StringComparison.OrdinalIgnoreCase) || p.Rule == text))) return null;
        }
        else if (destination != null && (target == null || target.WorkspaceRoots.Count > 1 ||
            w.Facts.Any(f=>f.DirectionId==destination && (f.Text==text || f.Title.Equals(title,StringComparison.OrdinalIgnoreCase))) ||
            w.Notes.Any(n=>!n.Revoked && n.DirectionId==destination && n.Text==text))) return null;

        string reason = destination == null ? "手动删除" : "手动移出";
        var before = JsonSerializer.SerializeToUtf8Bytes(new Backup(w.Preferences,w.Facts,w.RetiredFacts,w.Notes));
        if (personal != null)
        {
            if (!PreferenceService.Retire(w,personal)) return null;
            personal.ReviewReason = reason;
        }
        if (fact != null)
        {
            w.Facts.Remove(fact);
            w.RetiredFacts.Add(new(fact,reason,DateTimeOffset.Now));
        }
        if (note != null) w.Notes[w.Notes.IndexOf(note)] = note with { Revoked=true };

        if (destination == Personal)
            w.Preferences.Add(new UserPreference { Title=title, Rule=text, Source="手动归类", EvidenceIds=sources });
        else if (target != null)
            w.Facts.Add(new SceneFact("manual:"+Guid.NewGuid().ToString("N"),EvidenceIndex.Hash(text),target.Id,
                "项目知识",title,text,"手动归类",fact?.Path,shared,CopyRoot:target.WorkspaceRoots.SingleOrDefault(),EvidenceIds:sources));
        void Touch(Workspace work)
        {
            foreach (var d in work.Directions.Where(d=>d.Id==owner || d.Id==destination)) d.Revision++;
        }
        Touch(w);
        var expected = Stamp(w);
        return current =>
        {
            if (Stamp(current)!=expected) return false;
            var old = JsonSerializer.Deserialize<Backup>(before)!;
            current.Preferences = old.Preferences;
            current.Facts = old.Facts;
            current.RetiredFacts = old.RetiredFacts;
            current.Notes = old.Notes;
            Touch(current);
            return true;
        };
    }

    private sealed record Backup(System.Collections.Generic.List<UserPreference> Preferences,
        System.Collections.Generic.List<SceneFact> Facts, System.Collections.Generic.List<RetiredSceneFact> RetiredFacts,
        System.Collections.Generic.List<Note> Notes);
}
