using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal static class PriorityBoard
{
    internal static string Category(MemoryDocument m,PriorityStepLink link)
    {
        var topic=m.Topics.FirstOrDefault(t=>t.TopicId==link.TopicId);
        var category=topic?.Category??link.Category;
        return string.IsNullOrWhiteSpace(category)?"其他":category;
    }

    // Keep numbers, direction and negation. Similar descriptions are not sufficient
    // evidence to complete two different tasks.
    internal static string Key(string text)=>Regex.Replace(text.Normalize().Trim().TrimEnd('。','！','!'),@"\s+"," ").ToUpperInvariant();

    private static bool Same(MemoryDocument m,PriorityStepLink a,PriorityStepLink b)=>
        a.TopicId==b.TopicId && Category(m,a)==Category(m,b) && Key(a.Text)==Key(b.Text);

    internal static void Update(MemoryDocument m)
    {
        m.PriorityNextSteps=m.PriorityLinks.Where(p=>p.UserSelected&&!p.IsCompleted).Select(p=>p.Text).ToList();
    }

    internal static bool Add(MemoryDocument m,string text,string category,string topicId="")
    {
        if(string.IsNullOrWhiteSpace(text))return false;
        var link=new PriorityStepLink{Text=text.Trim(),BoundGoalText=text.Trim(),UserSelected=true,
            Category=category,TopicId=topicId};
        if(m.PriorityLinks.Any(p=>p.UserSelected&&!p.IsCompleted&&Same(m,p,link)))return false;
        m.PriorityLinks.Insert(0,link);
        m.PreviousPriorities.RemoveAll(p=>Same(m,p,link));
        Update(m);
        return true;
    }

    internal static bool Merge(MemoryDocument m,PriorityStepLink first,PriorityStepLink second,string text)
    {
        if(first==second || !m.PriorityLinks.Contains(first) || !m.PriorityLinks.Contains(second)
            || first.IsCompleted || second.IsCompleted || string.IsNullOrWhiteSpace(text)
            || Category(m,first)!=Category(m,second))return false;
        var category=Category(m,first);
        Remove(m,first);
        Remove(m,second);
        Add(m,text,category);
        return true;
    }

    internal static void Remove(MemoryDocument m,PriorityStepLink link)
    {
        m.PriorityLinks.Remove(link);
        if(!m.PreviousPriorities.Any(p=>Same(m,link,p)))m.PreviousPriorities.Insert(0,link);
        Update(m);
    }

    internal static bool Prepare(MemoryDocument m,string? folder=null)
    {
        var before=m.PriorityNextSteps.ToArray();
        bool changed=false;
        foreach(var p in m.PriorityLinks.ToArray())
        {
            if(p.IsCompleted)continue;
            if(!p.UserSelected || m.PriorityLinks.TakeWhile(x=>x!=p).Any(x=>!x.IsCompleted&&Same(m,x,p)))
            {
                Remove(m,p);
                changed=true;
            }
        }
        if(folder!=null)
        {
            var file=Path.Combine(folder,"priority-import.json");
            if(File.Exists(file))
            {
                try
                {
                    var seed=JsonSerializer.Deserialize<Seed>(File.ReadAllText(file));
                    if(seed!=null&&!string.IsNullOrWhiteSpace(seed.Id)&&!string.IsNullOrWhiteSpace(seed.Text)
                        && m.ImportedTodos.Add(seed.Id))
                    {
                        Add(m,seed.Text,seed.Category??"其他");
                        changed=true;
                    }
                }
                catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException)
                { App.LogCrash(e); }
            }
        }
        Update(m);
        return changed||!before.SequenceEqual(m.PriorityNextSteps);
    }
    private sealed record Seed(string Id,string Text,string Category);
}
