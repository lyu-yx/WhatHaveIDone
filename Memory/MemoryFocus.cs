using System;
using System.Linq;

namespace WhatHaveIDone;

internal sealed record MemoryRequest(string Client, string Session, string Cwd, string? IndexedSession, string? Agent);
internal sealed record SharedPreference(string Id, string Title, string Category, string Rule, string Revision,
    [property: System.Text.Json.Serialization.JsonIgnore] string? OriginKey = null);
internal sealed record ProjectRef(string Id, string Name);
internal sealed record SharedTodo(string? TopicId, string Text);
internal sealed record FocusSnapshot(SharedPreference[] UserPreferences, ProjectRef[] ProjectIndex,
    string Match, string? ScopedProjectMemory, SharedTodo[] PriorityTodos, WorkHandoff[] RecentWork);

// All consumers use the same visibility rules. No transport or client fields in the result.
internal static class MemoryFocus
{
    internal static string Revision(UserPreference p) => EvidenceIndex.Hash(
        System.Text.Json.JsonSerializer.Serialize(new {p.Id,p.Title,p.Rule,p.Category,p.Source,p.UpdatedAt}));

    internal static FocusSnapshot Read(MemoryDocument doc, string? cwd, string? project=null,
        string? directionId=null, string? indexedSession=null)
    {
        var work=doc.Work;
        var matches=ProjectScope.Resolve(work,cwd,project,directionId);
        if(matches.Length>1 && indexedSession!=null)
        {
            var owners=matches.Where(d=>d.Sessions.Contains(indexedSession)).ToArray();
            if(owners.Length==1)matches=owners;
        }
        var current=matches.Length==1 ? matches[0] : null;
        var path=cwd??project;
        bool timeline=current!=null && ProjectGroups.CanIncludeTimeline(work,current,path);
        bool scoped=new[]{cwd,project,directionId}.Any(x=>!string.IsNullOrWhiteSpace(x));
        var personal=work.Preferences.Where(p=>p.Visible).OrderByDescending(p=>p.Locked)
            .ThenByDescending(p=>p.UpdatedAt)
            .Select(p=>new SharedPreference(p.Id,GeminiClient.RedactSecrets(p.Title).Trim(),p.Category,
                AutoMemory.SharedRule(p),Revision(p),p.OriginKey))
            .Where(p=>p.Rule.Length>0).DistinctBy(p=>p.Rule).ToArray();
        var index=(scoped?matches:work.Directions.Where(d=>!d.Dormant))
            .Select(d=>new ProjectRef(d.Id,DisclosureFilter.Clean(d.Name))).ToArray();
        var todos=doc.PriorityLinks.Where(p=>timeline && !string.IsNullOrEmpty(p.TopicId) &&
            !p.IsCompleted && p.TopicId==current!.LinkedTopicId)
            .Select(p=>new SharedTodo(p.TopicId,DisclosureFilter.Clean(p.Text))).ToArray();
        return new(personal,index,current!=null?"matched":matches.Length>1?"ambiguous":scoped?"unmatched":"index",
            current==null?null:SceneSyncEngine.Brief(doc,current,false,path,includeHistory:false),todos,
            current==null?[]:WorkHandoff.ForProject(work,current,path,indexedSession));
    }
}
