using System;
using System.Linq;
using System.Collections.Generic;
namespace WhatHaveIDone;
internal static class MemorySearch
{
    public static IEnumerable<Hit> Find(IEnumerable<Transcript> source,string project,string query,string agent="",DateTimeOffset? since=null)
    {
        var comparison=query.Any(c=>char.ToUpperInvariant(c)!=char.ToLowerInvariant(c))
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return source.Where(x=>x.Project==project && (agent==""||x.Agent==agent))
        .SelectMany(x=>x.Rows.Where(r=>(since==null||r.Time>=since)&&r.Text.Contains(query,comparison))
        .Select(r=>new Hit(x,r))).OrderByDescending(x=>x.Entry.Time).ThenBy(x=>x.Entry.Id,StringComparer.Ordinal);
    }
}
