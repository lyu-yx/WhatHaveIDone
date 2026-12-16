using System;
using System.IO;
using System.Linq;
namespace WhatHaveIDone;
internal static class LegacyImporter
{
    internal static void Validate(MemoryDocument m)
    {
        if(m.Work==null || m.Topics==null || m.ArchivedTopics==null || m.PriorityLinks==null ||
           m.SyncedSessions==null || m.Topics.Concat(m.ArchivedTopics).Any(t=>t==null || t.NextGoals==null || t.SessionIds==null || t.DoneItems==null) ||
           m.Topics.GroupBy(t=>t.TopicId,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            throw new InvalidDataException("数据冲突，保留原件");
    }
}
