using System;
using System.Collections.Generic;

namespace WhatHaveIDone;

internal sealed record SessionMessage(string Role, string Text, DateTimeOffset When,string? EvidenceId=null);

internal sealed record SessionRecord(
    string Id,
    string RawSessionId,
    string Source,
    string Title,
    string ProjectName,
    string WorkingDirectory,
    string FilePath,
    DateTimeOffset Start,
    DateTimeOffset LastActivity,
    int MessageCount,
    int UserMessageCount,
    bool IsIndexOnly,
    string RecentSnippet,
    IReadOnlyList<SessionMessage> Messages);

internal sealed record SessionDelta(
    string SessionId,
    string Source,
    string Title,
    string ProjectName,
    string FilePath,
    DateTimeOffset LastActivity,
    IReadOnlyList<SessionMessage> Messages,
    bool IsNewSession);

internal sealed record AgentConnectionStatus(
    string Name,
    bool IsDetected,
    bool IsEnabled,
    int TotalSessions,
    int Recent24hSessions,
    string DiscoveredPath,
    string Detail);

internal sealed record ScanResult(
    IReadOnlyList<SessionRecord> Sessions,
    IReadOnlyList<SessionDelta> Changes,
    IReadOnlyList<AgentConnectionStatus> AgentStatuses,
    bool IsBaseline);

/// <summary>
/// Tracks exactly how far each session has already been absorbed into the living memory graph,
/// so unchanged sessions cost 0 tokens on future memory evolution cycles.
/// </summary>
internal sealed class SessionSyncCursor
{
    public string SessionId { get; set; } = "";
    public string Source { get; set; } = "";
    public int SyncedMessageCount { get; set; }
    public DateTimeOffset LastSyncedActivity { get; set; } = DateTimeOffset.MinValue;
    public string ContentFingerprint { get; set; } = "";
    public string AssignedTopicId { get; set; } = "";
    public List<string> AssignedTopicIds { get; set; } = new();
    public int UnassignedRetryCount { get; set; }
    public DateTimeOffset? LastAttemptedAt { get; set; }
}

/// <summary>
/// A persistent, semantically clustered topic thread that evolves across multiple sessions and days.
/// Always sorted by LastActivity descending.
/// </summary>
internal sealed class TopicThread
{
    public string TopicId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = ""; // 日常工作 | 前沿探索 | 工程开发 | 个人生活
    public string ContextSummary { get; set; } = "";
    public string Status { get; set; } = "进行中"; // 活跃中 | 进行中 | 待推进 | 已告一段落
    public List<string> DoneItems { get; set; } = new();
    public List<string> NextGoals { get; set; } = new();
    public List<string> Sources { get; set; } = new();
    public List<string> SessionIds { get; set; } = new();
    public int SessionCount { get; set; } = 1;
    public DateTimeOffset FirstSeen { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset LastActivity { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? ArchivedAt { get; set; }
}

internal sealed class PriorityStepLink
{
    public bool UserSelected { get; set; }
    public string Category { get; set; } = "";
    public string TopicId { get; set; } = "";
    public string Text { get; set; } = "";
    public string BoundGoalText { get; set; } = "";
    public bool IsCompleted { get; set; }
}

internal sealed class MemoryDocument
{
    public Workspace Work { get; set; } = new();
    public int SchemaVersion { get; set; } = 4;
    public string CurrentFocus { get; set; } = "";
    public string HourlySummary { get; set; } = "";
    public string DailySummary { get; set; } = "";
    public List<TopicThread> Topics { get; set; } = new();
    public List<TopicThread> ArchivedTopics { get; set; } = new();
    public List<PriorityStepLink> PreviousPriorities { get; set; } = [];
    public HashSet<string> ImportedTodos { get; set; } = [];
    public List<PriorityStepLink> PriorityLinks { get; set; } = new();
    public List<string> PriorityNextSteps { get; set; } = new();
    public List<string> CompletedPrioritySteps { get; set; } = new();
    public List<string> ManuallyCompletedItems { get; set; } = new();
    public List<string> ManuallyReopenedTodos { get; set; } = new();
    public Dictionary<string, string> ManualCategoryOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> DismissedTopicIds { get; set; } = new();
    public Dictionary<string, SessionSyncCursor> SyncedSessions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LastInputHash { get; set; } = "";
    public string LastModelUsed { get; set; } = "";
    public int EvolutionCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.MinValue;
    public DateTimeOffset LastCloudUpdate { get; set; } = DateTimeOffset.MinValue;
    public string ApiCallsDate { get; set; } = "";
    public int ApiCallsToday { get; set; }
    public int? AutoSyncsToday { get; set; }
    public int ManualSyncsToday { get; set; }

    internal void RefreshUsage(DateTime date)
    {
        string day = date.ToString("yyyy-MM-dd");
        if (ApiCallsDate != day)
        {
            ApiCallsDate = day;
            ApiCallsToday = ManualSyncsToday = EstimatedTokensToday = EstimatedTokensSavedToday = 0;
            AutoSyncsToday = 0;
        }
        // The old format only stored a total. Do not unexpectedly reopen a full budget.
        AutoSyncsToday ??= ApiCallsToday;
    }

    internal void RecordSync(bool automatic, DateTime date)
    {
        RefreshUsage(date);
        ApiCallsToday++;
        if (automatic) AutoSyncsToday++;
        else ManualSyncsToday++;
    }
    public int EstimatedTokensToday { get; set; }
    public int EstimatedTokensSavedToday { get; set; }
}

internal sealed class PriorityStepPatchItem
{
    public string TopicId { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>
/// Structured incremental patch returned by Gemini to evolve the living memory without discarding untouched older topics.
/// </summary>
internal sealed class MemoryEvolutionPatch
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement Digests {get;set;}
    public string CurrentFocus { get; set; } = "";
    public string HourlySummary { get; set; } = "";
    public string DailySummary { get; set; } = "";
    public List<TopicUpsert> UpsertTopics { get; set; } = new();
    public List<TopicMerge> MergeTopics { get; set; } = new();
    public List<string> RemoveTopicIds { get; set; } = new();
    public List<PriorityStepPatchItem> PriorityItems { get; set; } = new();
    public List<string> PriorityNextSteps { get; set; } = new();
}

internal sealed class TopicUpsert
{
    public string TopicId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string ContextSummary { get; set; } = "";
    public string Status { get; set; } = "进行中";
    public List<string> DoneItems { get; set; } = new();
    public List<string> NextGoals { get; set; } = new();
    public List<string> Sources { get; set; } = new();
    public List<string> LinkedSessionIds { get; set; } = new();
    public string? LastActivity { get; set; }
}

internal sealed class TopicMerge
{
    public string FromTopicId { get; set; } = "";
    public string IntoTopicId { get; set; } = "";
}

internal sealed class AppSettings
{
    public string[] NoisyFolders { get; set; } = [];
    public string CageProfileDirectory { get; set; } = "";
    public string CategoryHint { get; set; } = "";
    public bool AutoEvolve { get; set; } = true;
    public bool ConfirmBeforeManualSync { get; set; } = false;
    public bool EnableClaude { get; set; } = true;
    public bool EnableCodex { get; set; } = true;
    public bool EnableAntigravity { get; set; } = true;
    public string ThemeMode { get; set; } = "Auto"; // Auto | Dark | Light
    public double GlassOpacity { get; set; } = 0.78;
    public bool AlwaysOnTop { get; set; } = true;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? ExpandedWidth { get; set; }
    public string DockSide { get; set; } = "None"; // None | Left | Right
    public string? DockedMonitorDevice { get; set; }
    public int? SavedPhysicalLeft { get; set; }
    public int? SavedPhysicalTop { get; set; }
    public bool AutoHideWhenDocked { get; set; } = true;
    public string CollapsedStyle { get; set; } = "Hidden"; // Hidden | Hairline
    public int AutoSyncIntervalMinutes { get; set; } = 10;
    public bool EnableHistoryDream {get;set;}
    public bool EnableChineseSummaries { get; set; }
    public bool EnableAutoDream { get; set; }
    public int BackgroundEstimatedTokenBudget { get; set; } = 200_000;
    public decimal MemoryMonthlyUsd {get;set;} = 8m;
    public int DailyCallLimit { get; set; } = 80;
}

internal static class SyncPolicy
{
    public static bool Allows(bool automatic, AppSettings settings, MemoryDocument memory,
        DateTimeOffset now, DateTimeOffset lastAttempt)
    {
        memory.RefreshUsage(now.LocalDateTime);
        if (!automatic) return true;
        if (!settings.AutoEvolve || memory.AutoSyncsToday >= settings.DailyCallLimit) return false;
        var latest = memory.LastCloudUpdate > lastAttempt ? memory.LastCloudUpdate : lastAttempt;
        return now - latest >= TimeSpan.FromMinutes(Math.Clamp(settings.AutoSyncIntervalMinutes, 1, 1440));
    }
}
