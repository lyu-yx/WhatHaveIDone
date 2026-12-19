using System;
using System.Linq;

namespace WhatHaveIDone;

internal static class PreferenceService
{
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
