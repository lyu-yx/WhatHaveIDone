using System;
using System.Linq;

namespace WhatHaveIDone;

internal static class PreferenceService
{
    // Callers must commit this document using MemoryStore.Save before publishing changes.
    internal static (string Status, UserPreference? Preference) UpsertShared(MemoryDocument m,
        string title,string rule,string category,string source,string? expected)
    {
        var existing = m.Work.Preferences.FirstOrDefault(p =>
            string.Equals(p.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));

        if(expected!=null && expected!=(existing==null?"new":MemoryFocus.Revision(existing)))
            return ("偏好版本冲突，未写入。请重新读取最新偏好后核对改动。",null);
        string action;
        if (existing is not null)
        {
            if (!existing.Visible || existing.OriginKey!=null || existing.State!=PreferenceState.Active ||
                m.Work.Preferences.Count(p=>string.Equals(p.Title.Trim(),title,StringComparison.OrdinalIgnoreCase))!=1)
                return ("请在桌面端核对偏好状态与来源",null);
            if (existing.Locked)
                return ($"个人偏好「{existing.Title}」已被用户锁定，无法被 Agent 覆盖。", null);
            if(existing.Rule!=rule)
                existing.Versions=RuleEvolution.Append(existing.Versions,existing.Rule,existing.EvidenceIds,DateTimeOffset.Now);
            existing.Rule = rule;
            existing.Category = category;
            existing.Source = source;
            existing.Enabled = true;
            existing.UpdatedAt = DateTimeOffset.Now;
            action = "updated";
        }
        else
        {
            existing = new UserPreference
            {
                Category = category,
                Title = title,
                Rule = rule,
                Source = source,
                Enabled = true,
                Locked = false,
                UpdatedAt = DateTimeOffset.Now
            };
            m.Work.Preferences.Insert(0, existing);
            action = "created";
        }

        m.Work.Audit.Add($"{DateTime.Now:g} · MCP({source}) {(action == "created" ? "新增" : "更新")} 个人偏好：{title}");
        m.UpdatedAt = DateTimeOffset.Now;

        return (action,existing);
    }

    public static bool SuggestExit(UserPreference p,string reason)
    {
        if(p.Locked || p.State!=PreferenceState.Active || !p.Enabled)return false;
        p.State=PreferenceState.ExitCandidate;
        p.ReviewReason=DisclosureFilter.Clean(reason);
        return true;
    }

    public static bool Stale(UserPreference p,DateTimeOffset now) =>
        p.State==PreferenceState.Active && !p.Locked && p.Enabled && p.UpdatedAt<=now.AddDays(-45);

    public static bool Retire(Workspace w,UserPreference p,Direction? target=null)
    {
        if(p.Locked||p.State==PreferenceState.Retired)return false;
        if(target!=null)
        {
            if(!w.Directions.Contains(target))return false;
            w.Facts.Add(new("local:"+Guid.NewGuid().ToString("N"),EvidenceIndex.Hash(p.Rule),
                target.Id,"场景规范",p.Title,p.Rule,p.Source,null,p.Shared && p.Enabled));
            target.Revision++;
        }
        p.WasEnabled=p.Enabled;
        p.Enabled=false;
        p.State=PreferenceState.Retired;
        p.ReviewReason=target==null?"手动退出":"已降级 · "+target.Name;
        p.UpdatedAt=DateTimeOffset.Now;
        return true;
    }

    public static bool Keep(Workspace w,UserPreference p)
    {
        if(p.State==PreferenceState.Retired && w.Preferences.Any(x=>x!=p && x.State!=PreferenceState.Retired &&
            x.Title.Equals(p.Title,StringComparison.OrdinalIgnoreCase)))return false;
        if(p.State==PreferenceState.Retired)p.Enabled=p.WasEnabled;
        p.State=PreferenceState.Active;
        p.ReviewReason="";
        p.UpdatedAt=DateTimeOffset.Now;
        return true;
    }
}
