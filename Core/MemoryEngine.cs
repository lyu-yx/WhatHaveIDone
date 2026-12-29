using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WhatHaveIDone;

internal sealed record PendingSessionWork(
    SessionRecord Session,
    bool IsNewToMemory,
    string ExistingTopicId,
    string InferredCategory,
    IReadOnlyList<SessionMessage> DeltaMessages);

internal sealed record PendingWorkSummary(
    IReadOnlyList<PendingSessionWork> Items,
    double ActivityScore,
    int UnsyncedSessionCount,
    int TotalRemainingUnsyncedCount,
    int UnsyncedMessageCount,
    bool IsInitialBootstrap)
{
    public int ReusedSessions { get; init; }
}

internal static class MemoryEngine
{
    internal const double SessionLookbackDays = 60.0;
    internal const int MaxActiveTopics = 16;
    internal const int MaxUnassignedRetries = 3;
    internal static readonly TimeSpan UnassignedRetryCooldown = TimeSpan.FromHours(6);

    internal static List<string> GetCursorTopicIds(SessionSyncCursor? cursor)
    {
        var result = new List<string>();
        if (cursor is null) return result;
        if (cursor.AssignedTopicIds is { Count: > 0 })
        {
            foreach (var id in cursor.AssignedTopicIds)
            {
                if (!string.IsNullOrWhiteSpace(id) && !result.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase))
                    result.Add(id.Trim());
            }
        }
        if (!string.IsNullOrWhiteSpace(cursor.AssignedTopicId)
            && !result.Contains(cursor.AssignedTopicId.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            result.Insert(0, cursor.AssignedTopicId.Trim());
        }
        return result;
    }

    /// <summary>
    /// Upgrades older memory.json schemas without wiping active topics:
    /// - Frees orphaned sync cursors whose topic was previously sliced off by the old 7-topic cap
    /// - Ensures every topic has one of the 4 standard categories
    /// - Migrates or rebinds PriorityLinks deterministically to TopicThread.TopicId + NextGoals
    /// </summary>
    public static bool EnsureMemoryMigrated(MemoryDocument memory)
    {
        bool dirty = false;
        memory.Topics ??= new List<TopicThread>();
        memory.ArchivedTopics ??= new List<TopicThread>();
        memory.PriorityLinks ??= new List<PriorityStepLink>();
        memory.PriorityNextSteps ??= new List<string>();
        memory.CompletedPrioritySteps ??= new List<string>();
        memory.ManuallyCompletedItems ??= new List<string>();
        memory.ManuallyReopenedTodos ??= new List<string>();
        memory.ManualCategoryOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        memory.DismissedTopicIds ??= new List<string>();
        memory.SyncedSessions ??= new Dictionary<string, SessionSyncCursor>(StringComparer.OrdinalIgnoreCase);

        if (memory.DismissedTopicIds.Count > 0)
        {
            var dismissed = new HashSet<string>(memory.DismissedTopicIds, StringComparer.OrdinalIgnoreCase);
            if (memory.Topics.RemoveAll(t => dismissed.Contains(t.TopicId)) > 0)
                dirty = true;
        }

        // Older builds could leave a stale cursor even when the survivor still has the session ID.
        var owners = memory.Topics.SelectMany(t => t.SessionIds.Select(id => (id, t.TopicId)))
            .ToLookup(x => x.id, x => x.TopicId, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, cursor) in memory.SyncedSessions)
        {
            cursor.AssignedTopicIds ??= new List<string>();
            var existingIds = GetCursorTopicIds(cursor);
            var validExisting = existingIds
                .Where(tid => memory.Topics.Any(t => string.Equals(t.TopicId, tid, StringComparison.OrdinalIgnoreCase))
                              || memory.ArchivedTopics.Any(t => string.Equals(t.TopicId, tid, StringComparison.OrdinalIgnoreCase))
                              || memory.DismissedTopicIds.Contains(tid, StringComparer.OrdinalIgnoreCase))
                .ToList();
            var ownerMatches = owners[id].Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var m in ownerMatches)
            {
                if (!validExisting.Contains(m, StringComparer.OrdinalIgnoreCase))
                    validExisting.Add(m);
            }

            if (validExisting.Count > 0)
            {
                if (!cursor.AssignedTopicIds.SequenceEqual(validExisting, StringComparer.OrdinalIgnoreCase))
                {
                    cursor.AssignedTopicIds = validExisting;
                    dirty = true;
                }
                if (!string.Equals(cursor.AssignedTopicId, validExisting[0], StringComparison.OrdinalIgnoreCase))
                {
                    cursor.AssignedTopicId = validExisting[0];
                    dirty = true;
                }
            }
        }

        if (memory.SchemaVersion < 4)
        {
            var activeIds = new HashSet<string>(memory.Topics.Select(t => t.TopicId), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in memory.SyncedSessions.ToArray())
            {
                if (string.IsNullOrWhiteSpace(kv.Value.AssignedTopicId) || !activeIds.Contains(kv.Value.AssignedTopicId))
                {
                    memory.SyncedSessions.Remove(kv.Key);
                }
            }
            memory.SchemaVersion = Math.Max(4,memory.SchemaVersion);
            dirty = true;
        }

        foreach (var topic in memory.Topics)
        {
            if (memory.ManualCategoryOverrides.TryGetValue(topic.TopicId, out var manualCat) && !string.IsNullOrWhiteSpace(manualCat))
            {
                var normManual = SessionReader.NormalizeCategory(manualCat, topic.Title, topic.ContextSummary);
                if (topic.Category != normManual) { topic.Category = normManual; dirty = true; }
            }
            else if (string.IsNullOrWhiteSpace(topic.Category) || Array.IndexOf(SessionReader.AllCategories, topic.Category) < 0)
            {
                topic.Category = SessionReader.InferCategory(topic.Title, topic.ContextSummary, string.Join(" ", topic.NextGoals));
                dirty = true;
            }
        }

        if (memory.PriorityLinks.Count == 0 && memory.PriorityNextSteps.Count > 0)
        {
            foreach (var legacy in memory.PriorityNextSteps)
            {
                if (string.IsNullOrWhiteSpace(legacy)) continue;
                memory.PriorityLinks.Add(new PriorityStepLink
                {
                    Text = legacy.Trim(),
                    IsCompleted = IsMatchingAny(legacy, memory.CompletedPrioritySteps) || IsMatchingAny(legacy, memory.ManuallyCompletedItems)
                });
            }
            dirty = true;
        }

        if (RebindPriorityLinks(memory))
            dirty = true;

        return dirty;
    }

    internal static bool PrepareLoadedMemory(MemoryDocument memory)
    {
        memory.Topics ??= [];
        var categories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, category) in memory.ManualCategoryOverrides ?? new()) categories[id] = category;
        memory.ManualCategoryOverrides = categories;
        memory.SyncedSessions ??= new(StringComparer.OrdinalIgnoreCase);
        memory.PriorityLinks ??= [];
        foreach (var topic in memory.Topics)
        {
            topic.NextGoals ??= [];
            topic.DoneItems ??= [];
            topic.SessionIds ??= [];
            topic.Sources ??= [];
        }
        int before = memory.Topics.Count;
        memory.Topics.RemoveAll(t => memory.DismissedTopicIds?.Contains(t.TopicId, StringComparer.OrdinalIgnoreCase) == true);
        AutoConsolidateOverlappingTopics(memory);
        memory.Topics = memory.Topics.OrderByDescending(t => t.LastActivity).ToList();
        return EnsureMemoryMigrated(memory) || before != memory.Topics.Count;
    }

    public static PendingWorkSummary AnalyzePendingWork(
        IReadOnlyList<SessionRecord> sessions,
        MemoryDocument memory,
        TimeSpan? scopeWindow = null,
        bool forceReanalyze = false)
    {
        var isBootstrap = memory.Topics.Count == 0 && memory.EvolutionCount == 0;
        var now = DateTimeOffset.Now;
        var activeTopicIds = new HashSet<string>(memory.Topics.Select(t => t.TopicId), StringComparer.OrdinalIgnoreCase);
        var archivedTopicIds = new HashSet<string>(memory.ArchivedTopics.Select(t => t.TopicId), StringComparer.OrdinalIgnoreCase);

        // Include all sessions within 60 days (live + recent Codex session_index threads with meaningful titles)
        IEnumerable<SessionRecord> pool = sessions
            .Where(s => (now - s.LastActivity).TotalDays <= SessionLookbackDays
                        && (!s.IsIndexOnly || s.Title.Trim().Length >= 4))
            .OrderByDescending(s => s.LastActivity);

        List<SessionRecord> candidates;
        if (scopeWindow.HasValue)
        {
            var inWindow = pool.Where(s => (now - s.LastActivity) <= scopeWindow.Value).ToList();
            candidates = inWindow.Select(s=>s with { Messages=s.Messages.Where(m=>now-m.When<=scopeWindow.Value).ToArray() })
                .Where(s=>s.Messages.Count>0).ToList();
        }
        else
        {
            // Inspect up to 240 sessions across the 60-day window so no older unfinished work is invisible
            candidates = pool.Take(240).ToList();
        }

        var allPending = new List<PendingSessionWork>();
        double score = 0;
        var activeProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var session in candidates)
        {
            var fp = ComputeSessionFingerprint(session);
            memory.SyncedSessions.TryGetValue(session.Id, out var cursor);
            var inferredCat = SessionReader.InferCategory(session.Title, session.ProjectName, session.RecentSnippet);

            var assignedIds = GetCursorTopicIds(cursor);
            bool topicStillAlive = assignedIds.Any(id =>
                activeTopicIds.Contains(id)
                || archivedTopicIds.Contains(id)
                || memory.DismissedTopicIds.Contains(id, StringComparer.OrdinalIgnoreCase));
            var existingTopicTag = string.Join(",", assignedIds.Where(id => activeTopicIds.Contains(id)));

            if (!forceReanalyze && cursor is not null)
            {
                var unchangedCount = session.MessageCount <= cursor.SyncedMessageCount;
                var unchangedTime = (session.LastActivity - cursor.LastSyncedActivity).TotalSeconds < 5;
                var unchangedFp = string.Equals(cursor.ContentFingerprint, fp, StringComparison.Ordinal);
                if (unchangedCount && unchangedTime && unchangedFp)
                {
                    if (topicStillAlive) continue;

                    // Do not permanently skip substantive unassigned sessions; retry with bounded backoff.
                    bool eligibleRetry = !session.IsIndexOnly
                        && session.MessageCount >= 2
                        && session.UserMessageCount >= 1
                        && cursor.UnassignedRetryCount < MaxUnassignedRetries
                        && (cursor.LastAttemptedAt is null || (now - cursor.LastAttemptedAt.Value) >= UnassignedRetryCooldown);
                    if (!eligibleRetry) continue;

                    var retryTurns = PickRepresentativeTurns(session.Messages);
                    if (retryTurns.Count == 0) continue;

                    allPending.Add(new PendingSessionWork(session, true, "", inferredCat, retryTurns));
                    score += 1.6 + Math.Min(2, session.UserMessageCount) * 0.4;
                    if (!string.IsNullOrWhiteSpace(session.ProjectName)) activeProjects.Add(session.ProjectName);
                    continue;
                }

                var rawDeltaCount = Math.Max(1, session.MessageCount - cursor.SyncedMessageCount);
                var takeCount = Math.Min(6, Math.Max(2, Math.Min(rawDeltaCount, 5)));
                var deltaMsgs = PickIncrementalTurns(session.Messages, takeCount);
                if (deltaMsgs.Count == 0) continue;

                allPending.Add(new PendingSessionWork(session, false, existingTopicTag, inferredCat, deltaMsgs));
                score += deltaMsgs.Count(m => m.Role == "user") * 1.4 + deltaMsgs.Count(m => m.Role == "assistant") * 0.6;
                if (!string.IsNullOrWhiteSpace(session.ProjectName)) activeProjects.Add(session.ProjectName);
            }
            else if (cursor is null || (forceReanalyze && !topicStillAlive) || scopeWindow.HasValue)
            {
                var picked = PickRepresentativeTurns(session.Messages);
                if (picked.Count == 0) continue;

                allPending.Add(new PendingSessionWork(session, cursor is null, existingTopicTag, inferredCat, picked));
                score += session.IsIndexOnly ? 0.8 : 2.2 + Math.Min(3, session.UserMessageCount) * 0.6;
                if (!string.IsNullOrWhiteSpace(session.ProjectName)) activeProjects.Add(session.ProjectName);
            }
        }

        // If user explicitly clicked forceReanalyze and every 60-day session already had an active topic,
        // pick a broad stratified sample across all 60-day sessions for re-consolidation without clearing topics.
        if (forceReanalyze && allPending.Count == 0)
        {
            foreach (var session in candidates)
            {
                var picked = PickRepresentativeTurns(session.Messages);
                if (picked.Count == 0) continue;
                memory.SyncedSessions.TryGetValue(session.Id, out var cursor);
                var inferredCat = SessionReader.InferCategory(session.Title, session.ProjectName, session.RecentSnippet);
                allPending.Add(new PendingSessionWork(session, false, cursor?.AssignedTopicId ?? "", inferredCat, picked));
            }
            score = Math.Max(score, 4.0);
        }

        int reused = 0;
        if (!forceReanalyze && allPending.Count > 0)
        {
            // Filter before the batch cap. Never advance a cloud cursor for local work.
            var turns = memory.Work.Core.ToLookup(x => x.Session);
            allPending.RemoveAll(item =>
            {
                var session = item.Session;
                if (session.IsIndexOnly || session.Messages.LastOrDefault()?.Role != "assistant") return true;
                var latest = turns[session.Id].MaxBy(x => x.When);
                if (latest == null || latest.Sources.Length != 2 ||
                    latest.Sources[1] != session.Messages[^1].EvidenceId ||
                    WorkHandoff.From(memory.Work, latest) == null) return false;
                reused++;
                return true;
            });
            score = allPending.Sum(item => item.DeltaMessages.Count);
        }
        if (activeProjects.Count >= 2) score += 1.5;

        int batchCap = isBootstrap || forceReanalyze ? 18 : 15;
        var selected = SelectStratifiedBatch(allPending, batchCap);
        var selectedMsgs = selected.Sum(x => x.DeltaMessages.Count);

        return new PendingWorkSummary(
            selected,
            score,
            selected.Count,
            allPending.Count,
            selectedMsgs,
            isBootstrap) { ReusedSessions = reused };
    }

    /// <summary>
    /// Selects a diverse batch across incremental updates, all 4 categories (日常工作 / 个人生活 / 前沿探索 / 工程开发),
    /// all agents (Claude Host, Claude Cage, Codex, Antigravity), and distinct projects so noisy single-project bursts
    /// never starve older unfinished threads.
    /// </summary>
    private static List<PendingSessionWork> SelectStratifiedBatch(List<PendingSessionWork> pool, int maxCount)
    {
        if (pool.Count <= maxCount)
            return pool.OrderByDescending(p => p.Session.LastActivity).ToList();

        var ordered = pool
            .OrderBy(p => p.Session.IsIndexOnly ? 1 : 0) // Prefer full-transcript sessions first within same tier
            .ThenByDescending(p => p.Session.LastActivity)
            .ToList();

        var byTime = pool.OrderByDescending(p => p.Session.LastActivity).ToList();
        var chosen = new List<PendingSessionWork>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projectCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        bool TryTake(PendingSessionWork item, int perProjectCap)
        {
            if (chosen.Count >= maxCount) return false;
            if (seenIds.Contains(item.Session.Id)) return false;
            var projKey = NormalizeProjectBucket(item.Session);
            projectCounts.TryGetValue(projKey, out var cnt);
            if (cnt >= perProjectCap) return false;
            seenIds.Add(item.Session.Id);
            chosen.Add(item);
            projectCounts[projKey] = cnt + 1;
            return true;
        }

        // 1. Live incremental deltas on active sessions first (up to 5)
        foreach (var item in byTime.Where(p => !p.IsNewToMemory && !p.Session.IsIndexOnly).Take(6))
            TryTake(item, perProjectCap: 3);

        // 2. Guarantee representation across non-engineering categories (日常工作, 个人生活, 前沿探索) + 工程开发
        foreach (var cat in new[] { "日常工作", "个人生活", "前沿探索", "工程开发" })
        {
            var catItems = byTime.Where(p => p.InferredCategory == cat).ToList();
            foreach (var item in catItems)
            {
                if (chosen.Count(c => c.InferredCategory == cat) >= 4) break;
                TryTake(item, perProjectCap: 2);
            }
        }

        // 3. Guarantee representation across every connected Agent source (including Claude · Cage)
        foreach (var src in new[] { "Claude · Cage", "Claude Code", "Codex", "Antigravity" })
        {
            foreach (var item in ordered.Where(p => p.Session.Source == src))
            {
                if (chosen.Count(c => c.Session.Source == src) >= 3) break;
                TryTake(item, perProjectCap: 3);
            }
        }

        // 4. Fill remaining slots by recency while capping single noisy projects at 3
        foreach (var item in byTime)
        {
            if (chosen.Count >= maxCount) break;
            TryTake(item, perProjectCap: 3);
        }

        // 5. If slots still remain (e.g. only 1-2 projects exist), relax per-project cap
        foreach (var item in byTime)
        {
            if (chosen.Count >= maxCount) break;
            TryTake(item, perProjectCap: maxCount);
        }

        return chosen.OrderByDescending(p => p.Session.LastActivity).ToList();
    }

    private static string NormalizeProjectBucket(SessionRecord s)
    {
        if (s.IsIndexOnly) return "codex-idx:" + SessionReader.InferCategory(s.Title, "", s.RecentSnippet);
        if (!string.IsNullOrWhiteSpace(s.ProjectName) && !SessionReader.IsNoisyFolderName(s.ProjectName))
            return s.ProjectName.Trim();
        return s.Source + ":" + SessionReader.InferCategory(s.Title, "", s.RecentSnippet);
    }

    public static List<SessionMessage> PickIncrementalTurns(IReadOnlyList<SessionMessage> messages, int maxTurns)
    {
        if (messages.Count == 0) return new List<SessionMessage>();
        var filtered = messages.Where(m => !IsTrivialAck(m)).ToList();
        if (filtered.Count == 0) return new List<SessionMessage>();

        var slice = filtered.TakeLast(maxTurns).ToList();
        if (slice.Count > 0 && slice[0].Role == "assistant")
        {
            var idx = filtered.IndexOf(slice[0]);
            for (int i = idx - 1; i >= 0; i--)
            {
                if (filtered[i].Role == "user")
                {
                    slice.Insert(0, filtered[i]);
                    break;
                }
            }
        }
        return slice;
    }

    public static List<SessionMessage> PickRepresentativeTurns(IReadOnlyList<SessionMessage> messages)
    {
        var result = new List<SessionMessage>();
        if (messages.Count == 0) return result;

        var meaningful = messages.Where(m => !IsTrivialAck(m)).ToList();
        if (meaningful.Count == 0) meaningful = messages.ToList();

        var users = meaningful.Where(m => m.Role == "user").ToList();
        var assistants = meaningful.Where(m => m.Role == "assistant").ToList();

        void AddUnique(SessionMessage msg)
        {
            if (!result.Contains(msg)) result.Add(msg);
        }

        if (users.Count > 0) AddUnique(users[0]);
        if (users.Count >= 3) AddUnique(users[^2]);
        if (users.Count >= 2) AddUnique(users[^1]);
        if (assistants.Count >= 2) AddUnique(assistants[^2]);
        if (assistants.Count >= 1) AddUnique(assistants[^1]);

        return result.OrderBy(m => m.When).ToList();
    }

    private static bool IsTrivialAck(SessionMessage m)
    {
        if (m.Role != "user") return false;
        var t = m.Text.Trim();
        if (t.Length > 12) return false;
        return t.Equals("继续", StringComparison.OrdinalIgnoreCase)
               || t.Equals("好的", StringComparison.OrdinalIgnoreCase)
               || t.Equals("好", StringComparison.OrdinalIgnoreCase)
               || t.Equals("ok", StringComparison.OrdinalIgnoreCase)
               || t.Equals("yes", StringComparison.OrdinalIgnoreCase)
               || t.Equals("y", StringComparison.OrdinalIgnoreCase)
               || t.Equals("continue", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("/", StringComparison.Ordinal);
    }

    public static void ApplyEvolutionPatch(
        MemoryDocument memory,
        MemoryEvolutionPatch patch,
        IReadOnlyList<PendingSessionWork> processedItems,
        IReadOnlyList<SessionRecord> allSessions,
        string inputHash,
        string modelUsed)
    {
        var sessionById = allSessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in processedItems)
            sessionById[item.Session.Id] = item.Session;

        var dismissedSet = new HashSet<string>(memory.DismissedTopicIds, StringComparer.OrdinalIgnoreCase);

        // 0. Remove explicitly completed/obsolete trivial topics, BUT protect unfinished topics!
        if (memory.SchemaVersion < 5 && patch.RemoveTopicIds is { Count: > 0 })
        {
            var removeSet = new HashSet<string>(
                patch.RemoveTopicIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
                StringComparer.OrdinalIgnoreCase);
            memory.Topics.RemoveAll(t =>
                removeSet.Contains(t.TopicId)
                && (t.Status == "已告一段落" || t.NextGoals.Count == 0));
        }

        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Resolve(string id) => aliases.GetValueOrDefault(id.Trim(), id.Trim());
        if (patch.MergeTopics is { Count: > 0 })
        {
            foreach (var merge in patch.MergeTopics)
            {
                if (string.IsNullOrWhiteSpace(merge.FromTopicId) || string.IsNullOrWhiteSpace(merge.IntoTopicId)) continue;
                if (string.Equals(merge.FromTopicId, Resolve(merge.IntoTopicId), StringComparison.OrdinalIgnoreCase)) continue;
                var from = memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, Resolve(merge.FromTopicId), StringComparison.OrdinalIgnoreCase));
                var into = memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, Resolve(merge.IntoTopicId), StringComparison.OrdinalIgnoreCase));
                if (from is null || into is null || from == into) continue;

                MergeTopicInto(memory, into, from, aliases);
                memory.Topics.Remove(from);
            }
        }

        // 2. Apply topic upserts (create new or evolve existing)
        var sessionToTopics = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (patch.UpsertTopics is { Count: > 0 })
        {
            foreach (var up in patch.UpsertTopics)
            {
                if (string.IsNullOrWhiteSpace(up.Title)) continue;
                if (!string.IsNullOrWhiteSpace(up.TopicId) && dismissedSet.Contains(up.TopicId.Trim()))
                    continue;

                up.TopicId = Resolve(up.TopicId ?? "");
                var existing = memory.SchemaVersion >= 5
                    ? memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId,up.TopicId,StringComparison.OrdinalIgnoreCase))
                    : FindMatchingTopic(memory.Topics, up.TopicId, up.Title);
                if (existing is null)
                {
                    var candidateId = string.IsNullOrWhiteSpace(up.TopicId) ? MakeTopicId(up.Title) : up.TopicId.Trim();
                    if (dismissedSet.Contains(candidateId)) continue;
                    if (memory.Topics.Any(t=>string.Equals(t.TopicId,candidateId,StringComparison.OrdinalIgnoreCase)))
                        candidateId += "-"+Guid.NewGuid().ToString("N")[..8];

                    existing = new TopicThread
                    {
                        TopicId = candidateId,
                        Title = CleanTopicTitle(up.Title),
                        FirstSeen = DateTimeOffset.Now,
                        LastActivity = DateTimeOffset.MinValue
                    };
                    memory.Topics.Add(existing);
                }
                else
                {
                    existing.Title = CleanTopicTitle(up.Title);
                }

                if (!string.IsNullOrWhiteSpace(up.ContextSummary))
                    existing.ContextSummary = CleanSentence(up.ContextSummary, 160);

                if (!string.IsNullOrWhiteSpace(up.Status))
                    existing.Status = NormalizeStatus(up.Status);

                // Resolve category: user manual override wins; otherwise normalize Gemini category or infer locally
                if (memory.ManualCategoryOverrides.TryGetValue(existing.TopicId, out var manualCat) && !string.IsNullOrWhiteSpace(manualCat))
                {
                    existing.Category = SessionReader.NormalizeCategory(manualCat, existing.Title, existing.ContextSummary);
                }
                else
                {
                    existing.Category = SessionReader.NormalizeCategory(
                        up.Category,
                        existing.Title,
                        existing.ContextSummary,
                        string.Join(" ", up.NextGoals ?? new List<string>()));
                }

                var incomingDone = CleanBullets(up.DoneItems);
                if (incomingDone.Count > 0)
                    existing.DoneItems = ConsolidateBulletList(incomingDone, maxItems: 4);

                var incomingNext = CleanBullets(up.NextGoals)
                    .Where(g=>memory.SchemaVersion<5 || !CoreMemory.Optional(g) || existing.NextGoals.Contains(g)
                        || memory.ManuallyReopenedTodos.Contains(g))
                    .Where(g => !IsMatchingAny(g, memory.ManuallyCompletedItems))
                    .ToList();
                foreach (var reopened in memory.ManuallyReopenedTodos)
                {
                    if (existing.NextGoals.Any(ng => ComputeBigramSimilarity(NormalizeKey(ng), NormalizeKey(reopened)) >= 0.65)
                        && !IsMatchingAny(reopened, incomingNext))
                    {
                        incomingNext.Insert(0, reopened);
                    }
                }
                if (incomingNext.Count > 0 || existing.Status == "已告一段落")
                    existing.NextGoals = ConsolidateBulletList(incomingNext, int.MaxValue)
                        .Concat(existing.NextGoals.Skip(4).Where(g => existing.Status != "已告一段落"
                            && !IsMatchingAny(g, incomingDone) && !IsMatchingAny(g, memory.ManuallyCompletedItems)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var linkedIds = (up.LinkedSessionIds ?? new List<string>())
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .ToList();
                foreach (var sid in linkedIds)
                {
                    if (!existing.SessionIds.Contains(sid, StringComparer.OrdinalIgnoreCase))
                        existing.SessionIds.Add(sid);
                    if (!sessionToTopics.TryGetValue(sid, out var list))
                    {
                        list = new List<string>();
                        sessionToTopics[sid] = list;
                    }
                    if (!list.Contains(existing.TopicId, StringComparer.OrdinalIgnoreCase))
                        list.Add(existing.TopicId);
                }

                var realSessions = existing.SessionIds
                    .Where(sid => sessionById.ContainsKey(sid))
                    .Select(sid => sessionById[sid])
                    .ToList();

                if (realSessions.Count > 0)
                {
                    existing.Sources = realSessions
                        .Select(s => s.Source)
                        .Concat(existing.Sources)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var latestReal = realSessions.Max(s => s.LastActivity);
                    var earliestReal = realSessions.Min(s => s.Start);
                    if (latestReal > existing.LastActivity) existing.LastActivity = latestReal;
                    if (earliestReal < existing.FirstSeen || existing.FirstSeen == DateTimeOffset.MinValue) existing.FirstSeen = earliestReal;
                    existing.SessionCount = Math.Max(existing.SessionCount, realSessions.Count);
                }
                else
                {
                    if (up.Sources is { Count: > 0 })
                        existing.Sources = existing.Sources.Concat(up.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (!string.IsNullOrWhiteSpace(up.LastActivity)
                        && DateTimeOffset.TryParse(up.LastActivity, out var parsedLast)
                        && parsedLast > existing.LastActivity)
                    {
                        existing.LastActivity = parsedLast;
                    }
                }

                if (existing.LastActivity == DateTimeOffset.MinValue)
                {
                    existing.LastActivity = (!string.IsNullOrWhiteSpace(up.LastActivity) && DateTimeOffset.TryParse(up.LastActivity, out var fallbackLast))
                        ? fallbackLast
                        : DateTimeOffset.Now;
                }
            }
        }

        // 3. Consolidate overlapping topics while protecting all distinct unfinished topics (up to MaxActiveTopics = 16)
        memory.Topics.RemoveAll(t => string.IsNullOrWhiteSpace(t.Title) || dismissedSet.Contains(t.TopicId));
        AutoConsolidateOverlappingTopics(memory, aliases);
        foreach (var item in patch.PriorityItems ?? [])
            item.TopicId = Resolve(item.TopicId ?? "");

        memory.Topics = memory.Topics.OrderByDescending(t => t.LastActivity).ToList();

        // 4. Update global summaries & deterministic 2-way linked priority next steps
        if (!string.IsNullOrWhiteSpace(patch.CurrentFocus))
            memory.CurrentFocus = patch.CurrentFocus.Trim();
        if (!string.IsNullOrWhiteSpace(patch.HourlySummary))
            memory.HourlySummary = patch.HourlySummary.Trim();
        if (!string.IsNullOrWhiteSpace(patch.DailySummary))
            memory.DailySummary = patch.DailySummary.Trim();

        SyncPriorityLinksFromPatch(memory, patch);

        // 5. Advance per-session sync cursors (preserve multi-topic splits and track retries for unassigned sessions)
        var attemptTime = DateTimeOffset.Now;
        foreach (var work in processedItems)
        {
            var s = work.Session;
            memory.SyncedSessions.TryGetValue(s.Id, out var prevCursor);
            var assignedList = new List<string>();

            void AddIfLive(string rawId)
            {
                if (string.IsNullOrWhiteSpace(rawId)) return;
                var resolved = Resolve(rawId);
                if (memory.Topics.Any(t => string.Equals(t.TopicId, resolved, StringComparison.OrdinalIgnoreCase))
                    && !assignedList.Contains(resolved, StringComparer.OrdinalIgnoreCase))
                {
                    assignedList.Add(resolved);
                }
            }

            if (sessionToTopics.TryGetValue(s.Id, out var patchTids))
            {
                foreach (var tid in patchTids) AddIfLive(tid);
            }

            if (!string.IsNullOrWhiteSpace(work.ExistingTopicId))
            {
                foreach (var tid in work.ExistingTopicId.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    AddIfLive(tid);
            }

            if (assignedList.Count == 0)
            {
                // Match to closest active topic only when title/content similarity is high enough to avoid misassignment
                var matched = FindBestTopicForSession(memory.Topics, s);
                if (matched is not null)
                {
                    AddIfLive(matched.TopicId);
                    if (!matched.SessionIds.Contains(s.Id, StringComparer.OrdinalIgnoreCase))
                        matched.SessionIds.Add(s.Id);
                    if (!matched.Sources.Contains(s.Source, StringComparer.OrdinalIgnoreCase))
                        matched.Sources.Add(s.Source);
                }
            }

            memory.SyncedSessions[s.Id] = new SessionSyncCursor
            {
                SessionId = s.Id,
                Source = s.Source,
                SyncedMessageCount = s.MessageCount,
                LastSyncedActivity = s.LastActivity,
                ContentFingerprint = ComputeSessionFingerprint(s),
                AssignedTopicId = assignedList.FirstOrDefault() ?? "",
                AssignedTopicIds = assignedList,
                UnassignedRetryCount = assignedList.Count > 0 ? 0 : (prevCursor?.UnassignedRetryCount ?? 0) + 1,
                LastAttemptedAt = attemptTime
            };
        }

        memory.SchemaVersion = Math.Max(4,memory.SchemaVersion);
        memory.LastInputHash = inputHash;
        memory.LastModelUsed = modelUsed;
        memory.EvolutionCount++;
        memory.UpdatedAt = DateTimeOffset.Now;
        memory.LastCloudUpdate = DateTimeOffset.Now;
        if(memory.SchemaVersion>=5) CoreMemory.Reconcile(memory,memory.Work.Core);
    }

    // ==================== DETERMINISTIC 2-WAY PRIORITY ⇄ TOPIC LINKAGE ====================

    private static void SyncPriorityLinksFromPatch(MemoryDocument memory, MemoryEvolutionPatch patch)
    {
        if(memory.SchemaVersion>=5)
        {
            PriorityBoard.Prepare(memory);
            return;
        }
        var rawCandidates = new List<(string TopicId, string Text)>();
        if (patch.PriorityItems is { Count: > 0 })
        {
            foreach (var pi in patch.PriorityItems)
            {
                var clean = CleanSingleBullet(pi.Text);
                if (clean.Length >= 4)
                    rawCandidates.Add((pi.TopicId?.Trim() ?? "", clean));
            }
        }
        if (rawCandidates.Count == 0 && patch.PriorityNextSteps is { Count: > 0 })
        {
            foreach (var s in CleanBullets(patch.PriorityNextSteps))
                rawCandidates.Add(("", s));
        }

        if (rawCandidates.Count > 0)
        {
            var built = new List<PriorityStepLink>();
            foreach (var (rawTid, rawText) in rawCandidates)
            {
                if(memory.SchemaVersion>=5 && !memory.Topics.Any(t=>t.TopicId==rawTid&&t.NextGoals.Contains(rawText)))continue;
                if (IsMatchingAny(rawText, memory.ManuallyCompletedItems) || IsMatchingAny(rawText, memory.CompletedPrioritySteps))
                    continue;
                if (built.Any(b => IsSameStepText(b.Text, rawText)))
                    continue;

                built.Add(new PriorityStepLink
                {
                    TopicId = rawTid,
                    Text = rawText,
                    BoundGoalText = rawText,
                    IsCompleted = false
                });
                if (memory.SchemaVersion<5 && built.Count >= 5) break;
            }
            memory.PriorityLinks = built;
        }

        RebindPriorityLinks(memory);
        memory.PriorityNextSteps = memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
    }

    /// <summary>
    /// Ensures every PriorityStepLink is deterministically bound to an active TopicThread and an actual item in its NextGoals
    /// (or DoneItems if already completed), topping up from active topics if empty so both cards are always 100% linked.
    /// </summary>
    public static bool RebindPriorityLinks(MemoryDocument memory)
    {
        if(memory.SchemaVersion>=5)return PriorityBoard.Prepare(memory);
        bool changed = false;
        var activeTopics = memory.Topics.Where(t => t.Status != "已告一段落" || t.NextGoals.Count > 0).ToList();

        var validLinks = new List<PriorityStepLink>();
        foreach (var link in memory.PriorityLinks)
        {
            var text = CleanSingleBullet(link.Text);
            if (text.Length < 4) { changed = true; continue; }

            var topic = FindTopicForPriorityStep(memory.Topics, link.TopicId, text);
            if (topic is null)
            {
                if (validLinks.Any(l => string.IsNullOrEmpty(l.TopicId) && IsSameStepText(l.Text, text)))
                {
                    changed = true;
                    continue;
                }
                if (!string.IsNullOrEmpty(link.TopicId)) { link.TopicId = ""; changed = true; }
                validLinks.Add(link);
                continue;
            }

            if (!string.Equals(link.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase))
            {
                link.TopicId = topic.TopicId;
                changed = true;
            }

            if (!link.IsCompleted)
            {
                var bestGoal = FindBestMatchingBullet(text, topic.NextGoals, minThreshold: 0.28);
                if (bestGoal is not null)
                {
                    // Align BoundGoalText (and display Text if moderately close) to the exact NextGoal string on the Topic Card
                    if (link.BoundGoalText != bestGoal) { link.BoundGoalText = bestGoal; changed = true; }
                    if (ComputeBigramSimilarity(NormalizeKey(text), NormalizeKey(bestGoal)) >= 0.35 && link.Text != bestGoal)
                    {
                        link.Text = bestGoal;
                        changed = true;
                    }
                }
                else if (IsMatchingAny(text, topic.DoneItems, 0.58) && !IsMatchingAny(text, memory.ManuallyReopenedTodos))
                {
                    // Already completed inside the topic card!
                    link.IsCompleted = true;
                    link.BoundGoalText = FindBestMatchingBullet(text, topic.DoneItems, 0.45) ?? text;
                    changed = true;
                }
                else
                {
                    // Ensure this priority action actually appears in the bound topic's NextGoals so both cards display & toggle it together
                    topic.NextGoals.Insert(0, text);
                    link.BoundGoalText = text;
                    changed = true;
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(link.BoundGoalText))
                {
                    link.BoundGoalText = FindBestMatchingBullet(text, topic.DoneItems, 0.35) ?? text;
                    changed = true;
                }
            }

            if (!validLinks.Any(v => string.Equals(v.TopicId, link.TopicId, StringComparison.OrdinalIgnoreCase)
                                     && IsSameStepText(v.BoundGoalText, link.BoundGoalText)))
            {
                validLinks.Add(link);
            }
            else
            {
                changed = true;
            }
        }

        // Top up priority steps from top active topics if fewer than 3 active links exist
        if (memory.SchemaVersion<5 && validLinks.Count(l => !l.IsCompleted) < 3)
        {
            foreach (var topic in activeTopics.OrderByDescending(t => t.LastActivity))
            {
                if (validLinks.Count >= 5) break;
                var topGoal = topic.NextGoals.FirstOrDefault(g => !IsMatchingAny(g, memory.ManuallyCompletedItems));
                if (string.IsNullOrWhiteSpace(topGoal)) continue;
                if (validLinks.Any(v => IsSameStepText(v.Text, topGoal) || IsSameStepText(v.BoundGoalText, topGoal)))
                    continue;

                validLinks.Add(new PriorityStepLink
                {
                    TopicId = topic.TopicId,
                    Text = topGoal,
                    BoundGoalText = topGoal,
                    IsCompleted = false
                });
                changed = true;
            }
        }

        memory.PriorityLinks = validLinks;
        return changed;
    }

    public static TopicThread? CompletePriorityLink(MemoryDocument memory, PriorityStepLink link)
    {
        link.IsCompleted = true;
        if(link.UserSelected&&link.TopicId.Length==0)return null;
        RecordManualCompletion(memory, link.Text);
        if (!string.IsNullOrWhiteSpace(link.BoundGoalText) && link.BoundGoalText != link.Text)
            RecordManualCompletion(memory, link.BoundGoalText);

        var topic = memory.Topics.FirstOrDefault(t => !string.IsNullOrEmpty(link.TopicId) && string.Equals(t.TopicId, link.TopicId, StringComparison.OrdinalIgnoreCase));
        if (topic is null) return null;

        link.TopicId = topic.TopicId;
        if(link.UserSelected&&!topic.NextGoals.Contains(link.BoundGoalText))return null;
        var targetGoal = link.UserSelected ? link.BoundGoalText : FindBestMatchingBullet(
                             !string.IsNullOrWhiteSpace(link.BoundGoalText) ? link.BoundGoalText : link.Text,
                             topic.NextGoals,
                             minThreshold: 0.28)
                         ?? (!string.IsNullOrWhiteSpace(link.BoundGoalText) ? link.BoundGoalText : link.Text);

        topic.NextGoals.RemoveAll(g => link.UserSelected ? g==targetGoal : IsSameStepText(g, targetGoal) || IsSameStepText(g, link.Text));
        if (!topic.DoneItems.Any(d => IsSameStepText(d, targetGoal)))
            topic.DoneItems.Insert(0, targetGoal);
        link.BoundGoalText = targetGoal;
        topic.LastActivity = DateTimeOffset.Now;
        if (topic.NextGoals.Count == 0 && topic.Status is "待推进" or "进行中")
            topic.Status = "已告一段落";

        return topic;
    }

    public static TopicThread? ReopenPriorityLink(MemoryDocument memory, PriorityStepLink link)
    {
        link.IsCompleted = false;
        if(link.UserSelected&&link.TopicId.Length==0)return null;
        RecordManualReopen(memory, link.Text);
        if (!string.IsNullOrWhiteSpace(link.BoundGoalText) && link.BoundGoalText != link.Text)
            RecordManualReopen(memory, link.BoundGoalText);

        var topic = memory.Topics.FirstOrDefault(t => !string.IsNullOrEmpty(link.TopicId) && string.Equals(t.TopicId, link.TopicId, StringComparison.OrdinalIgnoreCase));
        if (topic is null) return null;

        link.TopicId = topic.TopicId;
        var restoreText = !string.IsNullOrWhiteSpace(link.BoundGoalText) ? link.BoundGoalText : link.Text;

        topic.DoneItems.RemoveAll(d => link.UserSelected ? d==restoreText : IsSameStepText(d, restoreText) || IsSameStepText(d, link.Text));
        if (!topic.NextGoals.Any(g => IsSameStepText(g, restoreText)))
            topic.NextGoals.Insert(0, restoreText);
        if (topic.Status == "已告一段落")
            topic.Status = "进行中";
        topic.LastActivity = DateTimeOffset.Now;

        return topic;
    }

    public static bool CompleteTopicGoal(MemoryDocument memory, TopicThread topic, string goal)
    {
        topic.NextGoals.RemoveAll(g => IsSameStepText(g, goal));
        if (!topic.DoneItems.Any(d => IsSameStepText(d, goal)))
            topic.DoneItems.Insert(0, goal);
        topic.LastActivity = DateTimeOffset.Now;
        if (topic.NextGoals.Count == 0 && topic.Status is "待推进" or "进行中")
            topic.Status = "已告一段落";

        RecordManualCompletion(memory, goal);

        bool touchedPriority = false;
        foreach (var link in memory.PriorityLinks)
        {
            bool sameTopic = string.Equals(link.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase);
            if (sameTopic && (!link.UserSelected||link.BoundGoalText==goal) && (IsSameStepText(link.BoundGoalText, goal) || IsSameStepText(link.Text, goal)))
            {
                link.TopicId = topic.TopicId;
                link.BoundGoalText = goal;
                link.IsCompleted = true;
                touchedPriority = true;
            }
        }
        return touchedPriority;
    }

    public static bool ReopenTopicDoneItem(MemoryDocument memory, TopicThread topic, string doneItem)
    {
        topic.DoneItems.RemoveAll(d => IsSameStepText(d, doneItem));
        if (!topic.NextGoals.Any(g => IsSameStepText(g, doneItem)))
            topic.NextGoals.Insert(0, doneItem);
        if (topic.Status == "已告一段落")
            topic.Status = "进行中";
        topic.LastActivity = DateTimeOffset.Now;

        RecordManualReopen(memory, doneItem);

        bool touchedPriority = false;
        foreach (var link in memory.PriorityLinks)
        {
            bool sameTopic = string.Equals(link.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase);
            if (sameTopic && (!link.UserSelected||link.BoundGoalText==doneItem) && (IsSameStepText(link.BoundGoalText, doneItem) || IsSameStepText(link.Text, doneItem)))
            {
                link.TopicId = topic.TopicId;
                link.BoundGoalText = doneItem;
                link.IsCompleted = false;
                touchedPriority = true;
            }
        }
        return touchedPriority;
    }

    public static void ArchiveTopic(MemoryDocument memory, TopicThread topic)
    {
        memory.ArchivedTopics ??= new List<TopicThread>();
        memory.Topics.RemoveAll(t => string.Equals(t.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase));
        memory.ArchivedTopics.RemoveAll(t => string.Equals(t.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase));

        topic.Status = "已归档";
        topic.ArchivedAt = DateTimeOffset.Now;
        memory.ArchivedTopics.Insert(0, topic);


        if (!string.IsNullOrWhiteSpace(topic.TopicId)
            && !memory.DismissedTopicIds.Contains(topic.TopicId, StringComparer.OrdinalIgnoreCase))
        {
            memory.DismissedTopicIds.Add(topic.TopicId);
        }

        memory.PriorityLinks.RemoveAll(p => string.Equals(p.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase));
        RebindPriorityLinks(memory);
        memory.PriorityNextSteps = memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
    }

    public static void RestoreArchivedTopic(MemoryDocument memory, TopicThread archived)
    {
        memory.ArchivedTopics ??= new List<TopicThread>();
        memory.ArchivedTopics.RemoveAll(t => string.Equals(t.TopicId, archived.TopicId, StringComparison.OrdinalIgnoreCase));
        memory.DismissedTopicIds.RemoveAll(id => string.Equals(id, archived.TopicId, StringComparison.OrdinalIgnoreCase));

        archived.ArchivedAt = null;
        archived.Status = archived.NextGoals.Count > 0 ? "进行中" : "待推进";
        archived.LastActivity = DateTimeOffset.Now;

        memory.Topics.RemoveAll(t => string.Equals(t.TopicId, archived.TopicId, StringComparison.OrdinalIgnoreCase));
        memory.Topics.Insert(0, archived);
        RebindPriorityLinks(memory);
        memory.PriorityNextSteps = memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
    }

    public static void DeleteArchivedTopicPermanently(MemoryDocument memory, TopicThread archived)
    {
        memory.ArchivedTopics ??= new List<TopicThread>();
        memory.ArchivedTopics.RemoveAll(t => string.Equals(t.TopicId, archived.TopicId, StringComparison.OrdinalIgnoreCase));
    }

    private static void RecordManualCompletion(MemoryDocument memory, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        memory.ManuallyReopenedTodos.RemoveAll(x => IsSameStepText(x, text));
        if (!IsMatchingAny(text, memory.ManuallyCompletedItems))
            memory.ManuallyCompletedItems.Add(text);
        if (memory.ManuallyCompletedItems.Count > 60)
            memory.ManuallyCompletedItems.RemoveRange(0, memory.ManuallyCompletedItems.Count - 60);

        if (!IsMatchingAny(text, memory.CompletedPrioritySteps))
            memory.CompletedPrioritySteps.Add(text);
        if (memory.CompletedPrioritySteps.Count > 40)
            memory.CompletedPrioritySteps.RemoveRange(0, memory.CompletedPrioritySteps.Count - 40);
    }

    private static void RecordManualReopen(MemoryDocument memory, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        memory.ManuallyCompletedItems.RemoveAll(x => IsSameStepText(x, text));
        memory.CompletedPrioritySteps.RemoveAll(x => IsSameStepText(x, text));
        if (!IsMatchingAny(text, memory.ManuallyReopenedTodos))
            memory.ManuallyReopenedTodos.Add(text);
        if (memory.ManuallyReopenedTodos.Count > 40)
            memory.ManuallyReopenedTodos.RemoveRange(0, memory.ManuallyReopenedTodos.Count - 40);
    }

    private static TopicThread? FindTopicForPriorityStep(List<TopicThread> topics, string? topicId, string stepText)
    {
        if (topics.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(topicId))
        {
            var byId = topics.FirstOrDefault(t => string.Equals(t.TopicId, topicId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }

        var norm = NormalizeKey(stepText);
        TopicThread? bestTopic = null;
        double bestScore = 0;

        foreach (var t in topics)
        {
            foreach (var g in t.NextGoals.Concat(t.DoneItems))
            {
                var ng = NormalizeKey(g);
                if (ng.Length == 0) continue;
                double sim = StepSimilarity(norm, ng);
                if (sim > bestScore) { bestScore = sim; bestTopic = t; }
            }

            double titleSim = StepSimilarity(norm, NormalizeKey(t.Title + " " + t.ContextSummary)) * 0.85;
            if (titleSim > bestScore) { bestScore = titleSim; bestTopic = t; }
        }

        return bestScore >= 0.16 ? bestTopic : null;
    }

    private static TopicThread? FindBestTopicForSession(List<TopicThread> topics, SessionRecord s)
    {
        if (topics.Count == 0) return null;
        var direct = topics.FirstOrDefault(t => t.SessionIds.Contains(s.Id, StringComparer.OrdinalIgnoreCase));
        if (direct is not null) return direct;

        var sessionKey = NormalizeKey($"{s.Title} {s.ProjectName} {s.RecentSnippet}");
        var sessionCat = SessionReader.InferCategory(s.Title, s.ProjectName, s.RecentSnippet);
        TopicThread? best = null;
        double bestScore = 0;
        foreach (var t in topics)
        {
            var topicKey = NormalizeKey($"{t.Title} {t.ContextSummary}");
            double score = ComputeBigramSimilarity(sessionKey, topicKey);
            if (t.Category == sessionCat) score += 0.08;
            if (score > bestScore) { bestScore = score; best = t; }
        }
        return bestScore >= 0.38 ? best : null;
    }

    private static string? FindBestMatchingBullet(string target, IReadOnlyList<string> candidates, double minThreshold)
    {
        var normT = NormalizeKey(target);
        if (normT.Length == 0 || candidates.Count == 0) return null;

        string? best = null;
        double bestSim = 0;
        foreach (var c in candidates)
        {
            var normC = NormalizeKey(c);
            if (normC.Length == 0) continue;
            double sim = StepSimilarity(normT, normC);
            if (sim > bestSim) { bestSim = sim; best = c; }
        }
        return bestSim >= minThreshold ? best : null;
    }

    internal static bool IsSameStepText(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        var na = NormalizeKey(a);
        var nb = NormalizeKey(b);
        if (na.Length == 0 || nb.Length == 0) return false;
        return StepSimilarity(na, nb) >= 0.56;
    }

    private static double StepSimilarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        if (Math.Min(a.Length, b.Length) < 6) return 0;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
            return 0.95;
        return ComputeBigramSimilarity(a, b);
    }

    private static TopicThread? FindMatchingTopic(List<TopicThread> topics, string? topicId, string title)
    {
        if (!string.IsNullOrWhiteSpace(topicId))
        {
            var byId = topics.FirstOrDefault(t => string.Equals(t.TopicId, topicId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }
        var normTitle = NormalizeKey(title);
        var exact = topics.FirstOrDefault(t => NormalizeKey(t.Title) == normTitle);
        if (exact is not null) return exact;

        return topics
            .Select(t => (Topic: t, Sim: ComputeBigramSimilarity(normTitle, NormalizeKey(t.Title))))
            .Where(x => x.Sim >= 0.52)
            .OrderByDescending(x => x.Sim)
            .Select(x => x.Topic)
            .FirstOrDefault();
    }

    private static void MergeTopicInto(MemoryDocument memory, TopicThread into, TopicThread from,
        Dictionary<string, string> aliases)
    {
        bool WasSource(string id) => string.Equals(id, from.TopicId, StringComparison.OrdinalIgnoreCase);
        if (!WasSource(into.TopicId))
        {
            foreach (var id in aliases.Keys.Where(k => WasSource(aliases[k])).ToArray())
                aliases[id] = into.TopicId;
            aliases[from.TopicId] = into.TopicId;
            foreach (var cursor in memory.SyncedSessions.Values)
            {
                if (WasSource(cursor.AssignedTopicId)) cursor.AssignedTopicId = into.TopicId;
                if (cursor.AssignedTopicIds is { Count: > 0 })
                {
                    var updated = new List<string>();
                    foreach (var tid in cursor.AssignedTopicIds)
                    {
                        var mapped = WasSource(tid) ? into.TopicId : tid;
                        if (!string.IsNullOrWhiteSpace(mapped) && !updated.Contains(mapped, StringComparer.OrdinalIgnoreCase))
                            updated.Add(mapped);
                    }
                    cursor.AssignedTopicIds = updated;
                }
            }
            foreach (var link in memory.PriorityLinks)
                if (WasSource(link.TopicId)) link.TopicId = into.TopicId;
            if (memory.ManualCategoryOverrides.Remove(from.TopicId, out var category))
                memory.ManualCategoryOverrides.TryAdd(into.TopicId, category);
            if (memory.ManualCategoryOverrides.TryGetValue(into.TopicId, out var manual))
                into.Category = manual;
        }
        if (string.IsNullOrWhiteSpace(into.ContextSummary) && !string.IsNullOrWhiteSpace(from.ContextSummary))
            into.ContextSummary = from.ContextSummary;
        if (string.IsNullOrWhiteSpace(into.Category) && !string.IsNullOrWhiteSpace(from.Category))
            into.Category = from.Category;
        into.DoneItems = ConsolidateBulletList(into.DoneItems.Concat(from.DoneItems).ToList(), maxItems: 4);
        into.NextGoals = into.NextGoals.Concat(from.NextGoals).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        into.Sources = into.Sources.Concat(from.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        into.SessionIds = into.SessionIds.Concat(from.SessionIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        into.SessionCount = Math.Max(into.SessionIds.Count, Math.Max(into.SessionCount, from.SessionCount));
        if (from.FirstSeen < into.FirstSeen) into.FirstSeen = from.FirstSeen;
        if (from.LastActivity > into.LastActivity) into.LastActivity = from.LastActivity;
    }

    internal static void AutoConsolidateOverlappingTopics(MemoryDocument memory, Dictionary<string, string>? aliases = null)
    {
        aliases ??= new(StringComparer.OrdinalIgnoreCase);
        var topics = memory.Topics;
        var ordered = topics.OrderByDescending(t => t.LastActivity).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var primary = ordered[i];
            var normA = NormalizeKey(primary.Title);
            for (int j = ordered.Count - 1; j > i; j--)
            {
                var candidate = ordered[j];
                var normB = NormalizeKey(candidate.Title);
                bool sharedSession = primary.SessionIds.Count > 0
                                     && candidate.SessionIds.Any(id => primary.SessionIds.Contains(id, StringComparer.OrdinalIgnoreCase));
                double titleSim = ComputeBigramSimilarity(normA, normB);
                bool prefixMatch = normA.Length >= 5 && normB.Length >= 5
                                   && (normA.Contains(normB[..Math.Min(6, normB.Length)], StringComparison.Ordinal)
                                       || normB.Contains(normA[..Math.Min(6, normA.Length)], StringComparison.Ordinal))
                                   && titleSim >= 0.38;

                bool shouldMerge = (memory.SchemaVersion < 5 && sharedSession)
                    || titleSim >= 0.52
                    || prefixMatch;
                if (shouldMerge)
                {
                    MergeTopicInto(memory, primary, candidate, aliases);
                    topics.Remove(candidate);
                    ordered.RemoveAt(j);
                }
            }
        }
    }

    private static List<string> ConsolidateBulletList(IReadOnlyList<string> items, int maxItems)
    {
        var result = new List<string>();
        var norms = new List<string>();
        foreach (var raw in items)
        {
            var clean = CleanSingleBullet(raw);
            if (clean.Length < 4) continue;
            var norm = NormalizeKey(clean);
            if (norm.Length == 0) continue;

            int dupIdx = -1;
            for (int i = 0; i < norms.Count; i++)
            {
                if (StepSimilarity(norms[i], norm) >= 0.58)
                {
                    dupIdx = i;
                    break;
                }
            }

            if (dupIdx >= 0)
            {
                if (result[dupIdx].Length < 14 && clean.Length > result[dupIdx].Length)
                {
                    result[dupIdx] = clean;
                    norms[dupIdx] = norm;
                }
                continue;
            }

            result.Add(clean);
            norms.Add(norm);
            if (result.Count >= maxItems) break;
        }
        return result;
    }

    internal static bool IsMatchingAny(string candidate, IEnumerable<string>? pool, double threshold = 0.60)
    {
        if (pool is null) return false;
        var normC = NormalizeKey(candidate);
        if (normC.Length == 0) return false;
        foreach (var item in pool)
        {
            var normP = NormalizeKey(item);
            if (normP.Length == 0) continue;
            if (StepSimilarity(normC, normP) >= threshold)
                return true;
        }
        return false;
    }

    private static double ComputeBigramSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
        if (a == b) return 1.0;
        if (a.Length < 2 || b.Length < 2) return a == b ? 1.0 : 0.0;

        var setA = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < a.Length - 1; i++) setA.Add(a.Substring(i, 2));

        var setB = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < b.Length - 1; i++) setB.Add(b.Substring(i, 2));

        int inter = 0;
        foreach (var bg in setA)
            if (setB.Contains(bg)) inter++;

        int union = setA.Count + setB.Count - inter;
        return union == 0 ? 0 : (double)inter / union;
    }

    private static string CleanSingleBullet(string? raw)
    {
        var clean = (raw ?? "").Trim().TrimStart('•', '-', '*', '·', '✓', '→', ' ');
        if (clean.Length > 260) clean = clean[..259] + "…";
        return clean;
    }

    private static List<string> CleanBullets(IEnumerable<string>? items)
    {
        var result = new List<string>();
        if (items is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in items)
        {
            var clean = CleanSingleBullet(raw);
            if (clean.Length < 4) continue;
            var key = NormalizeKey(clean);
            if (seen.Add(key)) result.Add(clean);
        }
        return result;
    }

    private static string CleanSentence(string? raw, int maxLen)
    {
        var clean = (raw ?? "").Trim();
        if (clean.Length == 0) return "";
        return clean.Length <= maxLen ? clean : clean[..(maxLen - 1)] + "…";
    }

    private static string CleanTopicTitle(string raw)
    {
        var t = (raw ?? "").Trim();
        if (SessionReader.IsNoisyFolderName(t)) t = "未归类开发事项";
        return t.Length <= 38 ? t : t[..37] + "…";
    }

    private static string NormalizeStatus(string raw)
    {
        var s = raw.Trim();
        if (s.Contains("活跃") || s.Contains("进行")) return s.Contains("活跃") ? "活跃中" : "进行中";
        if (s.Contains("阻塞") || s.Contains("卡住")) return "阻塞中";
        if (s.Contains("完成") || s.Contains("告一段落") || s.Contains("归档")) return "已告一段落";
        if (s.Contains("待")) return "待推进";
        return s.Length <= 6 ? s : "进行中";
    }

    private static string NormalizeKey(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    private static string MakeTopicId(string title)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(title.Trim().ToLowerInvariant()));
        return "topic-" + Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    internal static string ComputeSessionFingerprint(SessionRecord s)
    {
        var raw = $"{s.Id}|{s.MessageCount}|{s.LastActivity.ToUnixTimeSeconds()}|{s.Title}|{s.RecentSnippet}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16];
    }
}
