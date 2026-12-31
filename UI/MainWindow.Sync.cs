using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using IOPath = System.IO.Path;
using WpfPath = System.Windows.Shapes.Path;

namespace WhatHaveIDone;

public partial class MainWindow
{
    // ==================== CONTINUOUS REAL-TIME AUTO-SYNC & UNIFIED CONSOLIDATION ====================

    private string[] EnabledSources()
    {
        var list = new List<string>();
        if (_settings.EnableClaude) list.Add("Claude Code");
        if (_settings.EnableCodex) list.Add("Codex");
        if (_settings.EnableAntigravity) list.Add("Antigravity");
        return list.ToArray();
    }

    private bool _forceHistory;
    private async Task RebuildHistoryAsync()
    {
        if(_store.ReadOnly || _isExiting)return;
        FooterStatusText.Text="正在重扫本地历史会话…";
        if(_scan is {IsCompleted:false})await _scan;
        _indexedCore.Clear();
        _forceHistory=true;
        _codexStamp=null;
        _nextNativeCheck=default;
        await ScanAsync();
        if(!_forceHistory && _memory.Work.HistoryReceipt is {} receipt)
        {
            FooterStatusText.Text=$"已回顾 {receipt.Summarized} 个会话 · {receipt.Conclusions} 条结论";
            _statusUntil=DateTimeOffset.Now.AddSeconds(12);
            RenderCurrentTab(false);
        }
    }
    private DateTime? _lastLocalScan;
    private Task<bool>? _scan;
    private readonly Dictionary<string,WeakReference<Transcript>> _indexedCore=new(StringComparer.OrdinalIgnoreCase);
    private bool _manualPending;
    private DateTimeOffset _statusUntil;
    private DateTimeOffset _lastAutoAttempt = DateTimeOffset.MinValue;

    private Task<bool> ScanAsync() =>
        _scan is { IsCompleted: false } ? _scan : _scan = RefreshSessionsAsync();

    private async void BeginScan()
    {
        if (_isExiting || _scan is { IsCompleted: false }) return;
        if (await ScanAsync()) await TryAutoEvolveAsync();
        if (_memory.Work.LastPreferenceDream == default)
            await TryPreferenceBootstrapOrDreamAsync();
    }

    private async Task<bool> RefreshSessionsAsync()
    {
        var enabled = EnabledSources();
        try
        {
            var deep=_forceHistory || _memory.Work.HistoryReceipt?.Version!=HistoryReview.Version;
            var result = await Task.Run(() =>
            {
                var latest=SessionReader.Scan(enabled);
                if(deep && _liveSources)SessionReader.Backfill(enabled,_lifetime.Token);
                return latest;
            });
            if (_isExiting) return false;
            var changedSources=EvidenceIndex.Snapshot(enabled)
                .Where(t=>!_indexedCore.TryGetValue(t.File,out var old)||!old.TryGetTarget(out var value)||!ReferenceEquals(t,value)).ToArray();
            bool coreUpdated=false;
            if(changedSources.Length>0&&!_store.ReadOnly&&!_isModalDialogOpen)
            {
                var extracted=await Task.Run(()=>
                {
                    var ids=result.Sessions.Where(s=>!string.IsNullOrWhiteSpace(s.RawSessionId))
                        .GroupBy(s=>s.Id).Where(g=>g.Select(s=>s.RawSessionId).Distinct().Count()==1)
                        .ToDictionary(g=>g.Key,g=>g.First().RawSessionId);
                    return changedSources.SelectMany(CoreMemory.Parse)
                        .Select(row=>row with { RawSessionId=ids.GetValueOrDefault(row.Session) }).ToList();
                });
                if(_isExiting)return false;
                if(!_isModalDialogOpen)
                {
                    coreUpdated=CoreMemory.Merge(_memory,extracted);
                    if (coreUpdated)
                    {
                        SceneSyncEngine.Sync(_memory);
                        ProjectScope.RefreshRoots(_memory.Work, result.Sessions);
                    }
                    if(!coreUpdated||SaveMemory())foreach(var t in changedSources)_indexedCore[t.File]=new(t);
                }
            }
            if (!_store.ReadOnly && !_isModalDialogOpen && SceneSyncEngine.Sync(_memory))
                coreUpdated = SaveMemory();
            _lastLocalScan = DateTime.Now;
            _sessions = result.Sessions.ToList();
            _agentStatuses = result.AgentStatuses.ToList();
            if (_liveSources && !_store.ReadOnly && !_isModalDialogOpen && DateTime.UtcNow >= _nextNativeCheck)
            {
                _nextNativeCheck = DateTime.UtcNow.AddMinutes(1);
                var scan = await ReadNativeAsync();
                if (_isExiting) return false;
                if (!_isModalDialogOpen && enabled.SequenceEqual(EnabledSources())) coreUpdated |= CheckNativeChanges(scan);
            }

            if (result.Changes.Count > 0)
                _lastSessionChangeTime = DateTime.Now;

            bool rebuild=_forceHistory || _memory.Work.HistoryReceipt?.Version!=HistoryReview.Version;
            if(!_store.ReadOnly && !_isModalDialogOpen && (rebuild || changedSources.Length>0 || coreUpdated))
            {
                var before=_memory;
                var snapshot=MemoryStore.Clone(before);
                var additions=await Task.Run(()=>HistoryReview.Prepare(snapshot.Work,enabled,rebuild));
                var recaps=rebuild && enabled.Contains("Codex") && _liveSources
                    ? await Task.Run(()=>CodexHistory.Recaps(IOPath.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.UserProfile),".codex"),snapshot.Work)) : null;
                if(_isExiting)return false;
                if(before==_memory && !_store.HasExternalChange() && !_isModalDialogOpen && enabled.SequenceEqual(EnabledSources()))
                {
                    if(rebuild || additions.Count>0)
                    {
                        snapshot=MemoryStore.Clone(_memory);
                        if(rebuild)snapshot.Work.LocalRecaps=recaps??new();
                        HistoryReview.Apply(snapshot,additions,enabled,_sessions.Count,DateTimeOffset.Now);
                        if(_store.Save(snapshot))
                        {
                            _memory=snapshot;
                            coreUpdated=true;
                            _forceHistory=false;
                        }
                        else ShowStorageNotice(_store.Warning??"历史回顾未保存");
                    }
                }
                else _forceHistory=true;
            }
            _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
            UpdateAgentChips();
            UpdateFooterBadges();
            UpdateCollapsedHairlineVisual();

            if (!_isUpdating && !_manualPending && DateTimeOffset.Now >= _statusUntil)
            {
                FooterStatusText.Text = _memory.Topics.Count > 0
                    ? $"本地追踪 {_memory.Topics.Count} 个核心话题 · {DateTime.Now:HH:mm}"
                    : $"已连接 {_agentStatuses.Count(a => a.IsDetected)}/3 Agent · {_sessions.Count} 个会话";
            }

            if (TabMindMap.IsChecked == true && _mindMaps.ActiveSheetId == MindMapStore.AutoWorkspaceSheetId
                && !_choosingTask && Keyboard.FocusedElement is not TextBox && (coreUpdated || result.Changes.Count > 0))
                RenderCurrentTab(false);
            else if (TabSessions.IsChecked == true) RenderSessionListItems();
            else if ((TabFocus.IsChecked == true && (_memory.Topics.Count == 0||coreUpdated)) || (TabCoreMemory.IsChecked==true && coreUpdated))
                RenderCurrentTab(animateFade: false);

            return true;
        }
        catch (Exception error)
        {
            App.LogCrash(error);
            FooterStatusText.Text = "会话扫描失败，请稍后再试";
            return false;
        }
    }

    private bool AllowsSync(bool automatic) =>
        SyncPolicy.Allows(automatic, _settings, _memory, DateTimeOffset.Now, _lastAutoAttempt);

    private async Task TryAutoEvolveAsync()
    {
        if (_dreamRunning || _manualPending || _isUpdating || _isExiting || _isModalDialogOpen ||
            _scan is { IsCompleted: false } || !AllowsSync(true)) return;
        if (_pendingWork.Items.Count == 0 || !GeminiClient.HasApiKeyConfigured()) return;
        bool settled = DateTime.Now - _lastSessionChangeTime >= TimeSpan.FromSeconds(25);
        if (_memory.Topics.Count == 0 || settled || _pendingWork.ActivityScore >= 3.2)
            await RunUnifiedSyncAsync(automatic: true);
    }

    private async Task RunUnifiedSyncAsync(bool automatic, string? scopeLabel = null, TimeSpan? scopeWindow = null)
    {
        if (_store.ReadOnly || _manualPending || _isExiting || !AllowsSync(automatic)) return;
        if (_isUpdating && automatic) return;
        if(_isModalDialogOpen)return;
        if((_dreamRunning||_isUpdating) && !automatic)
        {
            _manualPending=true;
            FooterStatusText.Text="后台任务进行中，手动同步已排队";
            try{while((_dreamRunning||_isUpdating)&&!_isExiting)await Task.Delay(150);}
            finally{_manualPending=false;}
            if(_isExiting)return;
        }
        if (automatic)
        {
            await SendSyncAsync(true, scopeLabel, scopeWindow);
            return;
        }

        // Hold the manual slot through local scanning and the optional preview dialog.
        _manualPending = true;
        SyncButton.IsEnabled = false;
        SyncButtonLabel.Text = "扫描中";
        FooterStatusText.Text = "正在检查最新会话…";
        try
        {
            if (await ScanAsync() && !_isExiting)
                await SendSyncAsync(false, scopeLabel, scopeWindow);
        }
        finally
        {
            _manualPending = false;
            SyncButton.IsEnabled = true;
            SyncButtonLabel.Text = "同步";
            _statusUntil = DateTimeOffset.Now.AddSeconds(30);
        }
    }

    private async Task SendSyncAsync(bool automatic, string? scopeLabel, TimeSpan? scopeWindow)
    {
        if (_sessions.Count == 0)
        {
            FooterStatusText.Text = "暂未发现本机会话";
            return;
        }
        var work = scopeWindow == null ? _pendingWork : MemoryEngine.AnalyzePendingWork(_sessions, _memory, scopeWindow);
        if (work.Items.Count == 0)
        {
            if (!automatic) FooterStatusText.Text = work.ReusedSessions > 0
                ? $"已复用 {work.ReusedSessions} 个会话的结论，无需调用主线模型"
                : "没有需要整理的新回复";
            return;
        }
        if (!GeminiClient.HasApiKeyConfigured())
        {
            FooterStatusText.Text = "本地扫描完成 · 任务导图可用，尚未配置整理模型";
            return;
        }
        var modeLabel = scopeLabel ?? (work.IsInitialBootstrap ? "首次建立主线记忆"
            : automatic ? "后台自动同步与合并" : "增量同步与合并");

        var prepared = GeminiClient.PrepareEvolution(work, _memory, modeLabel);
        if (prepared.SessionCount == 0)
        {
            FooterStatusText.Text="没有可发送的新片段，请检查筛选或已排除的来源";
            return;
        }

        if (string.Equals(prepared.InputHash, _memory.LastInputHash, StringComparison.Ordinal))
        {
            if (!automatic) FooterStatusText.Text = "内容没有变化，已跳过重复请求";
            return;
        }

        if (!automatic && _settings.ConfirmBeforeManualSync)
        {
            _isModalDialogOpen = true;
            try
            {
                var dialog = new PreviewDialog(prepared) { Owner = this };
                if (dialog.ShowDialog() != true)
                {
                    FooterStatusText.Text = "已取消手动同步";
                    return;
                }
            }
            finally
            {
                _isModalDialogOpen = false;
            }
        }

        var beforeSnapshots = _memory.Topics
            .Select(t => new TopicSnapshot(t.TopicId, t.Title, t.DoneItems.ToList(), t.NextGoals.ToList()))
            .ToList();

        _isUpdating = true;
        if (automatic) _lastAutoAttempt = DateTimeOffset.Now;
        SyncButton.IsEnabled = false;
        SyncButtonLabel.Text = "同步中";
        var spin = new RotateTransform();
        SyncGlyph.RenderTransform = spin;
        if (Motion.Enabled)
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.6))
                { RepeatBehavior = RepeatBehavior.Forever });
        FooterStatusText.Text = $"正在同步 {prepared.SessionCount} 个活跃会话进展…";
        UpdateCollapsedHairlineVisual();

        try
        {


            void RecordSuccess(int estTokens, int estSavedTokens)
            {
                _memory.RecordSync(automatic, DateTime.Today);
                _memory.EstimatedTokensToday += estTokens;
                _memory.EstimatedTokensSavedToday += estSavedTokens;
                SaveMemory();
                Dispatcher.BeginInvoke(UpdateFooterBadges);
            }

            var result = await GeminiClient.EvolveMemoryAsync(prepared, _lifetime.Token, recordApiSuccess: RecordSuccess,automatic:automatic);

            var next=MemoryStore.Clone(_memory);
            MemoryEngine.ApplyEvolutionPatch(next, result.Patch, prepared.ProcessedItems, _sessions, prepared.InputHash, result.ModelUsed);
            CoverageLedger.Record(next,prepared);
            CoreDigest.Record(next.Work,prepared.ProcessedItems.SelectMany(i=>i.DeltaMessages).ToArray(),result.Patch.Digests);
            if(scopeWindow!=null) next.SyncedSessions=_memory.SyncedSessions;
            SceneSyncEngine.Sync(next);
            ProjectScope.RefreshRoots(next.Work,_sessions);
            _nextNativeCheck=DateTime.MinValue;
            if(!_store.Save(next)) throw new IOException(_store.Warning);
            _memory=next;

            _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
            FooterStatusText.Text = $"{(automatic ? "已自动同步" : "已手动同步")} · {_memory.Topics.Count} 个核心话题 · {DateTime.Now:HH:mm}";

            var animPlans = ComputeTopicAnimationPlans(beforeSnapshots, _memory.Topics);
            if (animPlans.Count > 0)
            {
                if (!_isDockCollapsed && IsVisible && TabFocus.IsChecked == true)
                {
                    _pendingTopicAnimations = null;
                    RenderTopicsViewWithAnimations(animPlans);
                }
                else
                {
                    _pendingTopicAnimations = animPlans;
                    _pendingAnimCreatedAt = DateTime.UtcNow;
                    RenderCurrentTab(animateFade: false);
                }
            }
            else
            {
                RenderCurrentTab(animateFade: true);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var safeMsg = GeminiClient.RedactSecrets(ex.Message);
            _statusUntil = DateTimeOffset.Now.AddSeconds(45);
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(IOPath.Combine(DataDir, "sync.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({modeLabel}) {GeminiClient.RedactSecrets(ex.ToString())}\n\n");
            }
            catch { }
            FooterStatusText.Text = safeMsg.Contains("HTTP 429", StringComparison.Ordinal)
                ? "整理模型限流或配额不足（429），请稍后再试"
                : automatic ? $"后台同步稍后重试：{safeMsg}" : $"同步未完成：{safeMsg}";
            RenderCurrentTab(animateFade: false);
        }
        finally
        {
            _isUpdating = false;
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            SyncButton.IsEnabled = true;
            UpdateFooterBadges();
            UpdateApiStatusVisual();
            UpdateCollapsedHairlineVisual();
        }
    }

    // ==================== CHOREOGRAPHED MILESTONE EVOLUTION ANIMATION ENGINE ====================

    private void TryPlayQueuedEvolutionAnimation()
    {
        if (_pendingTopicAnimations is null || _pendingTopicAnimations.Count == 0) return;
        if ((DateTime.UtcNow - _pendingAnimCreatedAt).TotalMinutes > 20)
        {
            _pendingTopicAnimations = null;
            return;
        }
        if (TabFocus.IsChecked != true) return;

        var plans = _pendingTopicAnimations;
        _pendingTopicAnimations = null;
        RenderTopicsViewWithAnimations(plans);
    }

    private void RenderTopicsViewWithAnimations(Dictionary<string, TopicCardAnimPlan> animPlans)
    {
        if (!_isLoaded) return;
        ContentHost.Children.Clear();
        RenderTopicsView(animPlans);
    }

    private static Dictionary<string, TopicCardAnimPlan> ComputeTopicAnimationPlans(
        IReadOnlyList<TopicSnapshot> beforeList,
        IReadOnlyList<TopicThread> afterList)
    {
        var plans = new Dictionary<string, TopicCardAnimPlan>(StringComparer.OrdinalIgnoreCase);
        if (beforeList.Count == 0) return plans;

        foreach (var after in afterList)
        {
            var prior = beforeList.FirstOrDefault(b => string.Equals(b.TopicId, after.TopicId, StringComparison.OrdinalIgnoreCase))
                        ?? beforeList
                            .Select(b => (Snap: b, Sim: TextSimilarity(b.Title, after.Title)))
                            .Where(x => x.Sim >= 0.48)
                            .OrderByDescending(x => x.Sim)
                            .Select(x => x.Snap)
                            .FirstOrDefault();

            if (prior is null)
            {
                var newPlan = new TopicCardAnimPlan { IsBrandNewTopic = true };
                for (int i = 0; i < after.DoneItems.Count; i++)
                    newPlan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.FreshAppear, null);
                plans[after.TopicId] = newPlan;
                continue;
            }

            var resolvedGoals = prior.NextGoals
                .Where(og => !after.NextGoals.Any(ng => TextSimilarity(og, ng) >= 0.56))
                .ToList();

            var supersededDones = prior.DoneItems
                .Where(od => !after.DoneItems.Any(nd => TextSimilarity(od, nd) >= 0.62))
                .ToList();

            var plan = new TopicCardAnimPlan();
            bool hasChange = false;

            for (int i = 0; i < Math.Min(4, after.DoneItems.Count); i++)
            {
                var curDone = after.DoneItems[i];
                bool existedBefore = prior.DoneItems.Any(od => TextSimilarity(od, curDone) >= 0.62);
                if (existedBefore)
                {
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.Static, null);
                    continue;
                }

                hasChange = true;

                var matchedGoal = resolvedGoals
                    .OrderByDescending(rg => TextSimilarity(rg, curDone))
                    .FirstOrDefault();

                if (matchedGoal is not null)
                {
                    resolvedGoals.Remove(matchedGoal);
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.PromotedFromGoal, matchedGoal);
                }
                else if (supersededDones.Count > 0)
                {
                    var replaced = supersededDones
                        .OrderByDescending(sd => TextSimilarity(sd, curDone))
                        .First();
                    supersededDones.Remove(replaced);
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.ReplacedOutdated, replaced);
                }
                else
                {
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.FreshAppear, null);
                }
            }

            for (int g = 0; g < Math.Min(3, after.NextGoals.Count); g++)
            {
                var curGoal = after.NextGoals[g];
                if (!prior.NextGoals.Any(og => TextSimilarity(og, curGoal) >= 0.58))
                {
                    plan.FreshGoalIndices.Add(g);
                    hasChange = true;
                }
            }

            if (hasChange)
                plans[after.TopicId] = plan;
        }

        return plans;
    }

    private static double TextSimilarity(string a, string b)
    {
        static string Norm(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            return sb.ToString();
        }

        var na = Norm(a);
        var nb = Norm(b);
        if (na.Length == 0 || nb.Length == 0) return 0;
        if (na == nb) return 1.0;
        if (na.Contains(nb, StringComparison.Ordinal) || nb.Contains(na, StringComparison.Ordinal))
            return 0.82;
        if (na.Length < 2 || nb.Length < 2) return 0;

        var setA = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < na.Length - 1; i++) setA.Add(na.Substring(i, 2));
        var setB = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < nb.Length - 1; i++) setB.Add(nb.Substring(i, 2));

        int inter = 0;
        foreach (var x in setA)
            if (setB.Contains(x)) inter++;
        int union = setA.Count + setB.Count - inter;
        return union == 0 ? 0 : (double)inter / union;
    }
}
