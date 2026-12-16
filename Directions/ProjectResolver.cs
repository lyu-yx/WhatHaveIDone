using System;
using System.Linq;
using System.Collections.Generic;
namespace WhatHaveIDone;
internal static class ProjectResolver
{
    internal static Transcript[] Resolve(Workspace w,IEnumerable<Transcript> data)
        => data.Select(t=>t with { Project=w.ProjectAliases.GetValueOrDefault(t.Project,t.Project),
            Rows=t.Rows.Where(e=>!w.Forgotten.Contains(e.Id)).ToArray() }).ToArray();

    internal static void Link(Workspace w,string source,string target)
    {
        if(source==target || w.ProjectAliases.ContainsKey(target)||w.ProjectAliases.ContainsKey(source)
            || w.ProjectAliases.Values.Contains(source)||w.Directions.Any(d=>d.Projects.Contains(source)))
            throw new InvalidOperationException("只可将未建立方向的独立来源绑定至当前项目");
        w.ProjectAliases[source]=target;
        foreach(var d in w.Directions.Where(d=>d.Projects.Contains(target))) d.Revision++;
    }
}
