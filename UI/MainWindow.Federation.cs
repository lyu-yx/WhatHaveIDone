using System;
using System.Linq;
using System.Threading.Tasks;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private readonly bool _liveSources;
    private string? _codexStamp;
    private DateTime _nextNativeCheck;
    private DateTime? _lastNativeScan;

    private Task<NativeScan> ReadNativeAsync()
    {
        var enabled = EnabledSources();
        var prior = _memory.Work.CodexHistory;
        return Task.Run(() =>
        {
            var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var scan=AgentMemoryImporter.Scan(home,CageVmSync.MirrorRoot,enabled);
            if(enabled.Contains("Codex"))
                scan.History=CodexHistory.Read(System.IO.Path.Combine(home,".codex"),prior,_codexStamp);
            return scan;
        });
    }

    private bool CheckNativeChanges(NativeScan scan)
    {
        var next = MemoryStore.Clone(_memory);
        var rootsChanged = ProjectScope.RefreshRoots(next.Work, _sessions);
        var changes = AgentMemoryImporter.AutoSync(next, scan, _sessions);
        _lastNativeScan = DateTime.Now;
        var historyChanged=HistoryPreferences.Sync(next,scan.History,EnabledSources());
        bool reconciled=_settings.EnableHistoryDream && _settings.AutoEvolve &&
            DreamEngine.ReconcileEvidence(next.Work,DateTimeOffset.Now,EnabledSources());
        if (!changes.AnyChange && !rootsChanged && !historyChanged && !reconciled)
        {
            _codexStamp=scan.History?.Stamp;
            return false;
        }
        if (!_store.Save(next))
        {
            ShowStorageNotice(_store.Warning ?? "记忆暂未保存");
            _nextNativeCheck = DateTime.UtcNow.AddSeconds(15);
            return false;
        }
        _codexStamp=scan.History?.Stamp;
        _memory = next;
        return true;
    }

    private DateTime _historyCheck;
    private string? _historyStatus;
    private void HistoryDreamChanged(object sender,System.Windows.RoutedEventArgs e)
    {
        if(_suppressEvents||!_isLoaded)return;
        _settings.EnableHistoryDream=HistoryDreamCheck.IsChecked==true;
        _historyCheck=default;
        SaveSettings();
    }

    private async Task TryHistoryAsync()
    {
        if(!_liveSources || _dreamRunning || _isUpdating || _manualPending || _isExiting || _isModalDialogOpen ||
            !_settings.EnableHistoryDream || !_settings.AutoEvolve || _store.ReadOnly || DateTime.UtcNow<_historyCheck)return;
        _historyCheck=DateTime.UtcNow.AddMinutes(2);
        if(!GeminiClient.HasApiKeyConfigured())return;
        var now = DateTimeOffset.Now;
        var draft=DreamEngine.PrepareHistory(_memory.Work,EnabledSources(),now);
        if(draft==null)return;
        _dreamRunning=true;
        try
        {
            var batch=await GeminiClient.DreamAsync(draft.Prompt,true,_lifetime.Token);
            if(_isExiting||!_settings.EnableHistoryDream||!_settings.AutoEvolve)return;
            var next=MemoryStore.Clone(_memory);
            if(!DreamEngine.ApplyHistory(next.Work,draft,batch,EnabledSources(),now))
            {
                next.Work.DeferredReviews[DreamEngine.ReviewKey(draft)]=now.AddDays(7);
                _historyStatus=$"{now:HH:mm} 本批未通过校验，已暂缓，其他项目继续整理";
                next.Work.LastReviewSummary=$"{now:MM-dd} "+_historyStatus;
                if(_store.Save(next))_memory=next;
                FooterStatusText.Text=_historyStatus;
                return;
            }
            var revised=next.Work.Facts.Count(f=>_memory.Work.Facts.Any(old=>old.OriginKey==f.OriginKey && old.Text!=f.Text));
            _historyStatus=$"{now:HH:mm} 审阅 {draft.Rows.Length} 条，新增 {next.Work.Facts.Count-_memory.Work.Facts.Count} 条，修订 {revised} 条";
            next.Work.LastReviewSummary=$"{now:MM-dd} "+_historyStatus;
            if(!_store.Save(next)){ShowStorageNotice(_store.Warning??"偏好保存失败");return;}
            _memory=next;
            if(TabCoreMemory.IsChecked==true)RenderCurrentTab(false);
        }
        catch(Exception ex)
        {
            _historyCheck=DateTime.UtcNow.AddMinutes(30);
            _historyStatus=$"{now:HH:mm} 历史整理暂缓 · "+DisclosureFilter.Clean(ex.Message);
            FooterStatusText.Text=_historyStatus;
        }
        finally { _dreamRunning=false; }
    }

    private DateTime _summaryCheck;
    private void ChineseSummaryChanged(object sender,System.Windows.RoutedEventArgs e)
    {
        if(_suppressEvents || !_isLoaded)return;
        _settings.EnableChineseSummaries=ChineseSummaryCheck.IsChecked==true;
        _summaryCheck=default;
        SaveSettings();
    }

    private async Task TrySummariesAsync()
    {
        if(!_liveSources || _dreamRunning || _isUpdating || _manualPending || _isExiting || _isModalDialogOpen ||
            !_settings.EnableChineseSummaries || !_settings.AutoEvolve || _store.ReadOnly ||
            DateTime.UtcNow<_summaryCheck)return;
        _summaryCheck=DateTime.UtcNow.AddMinutes(1);
        if(!GeminiClient.HasApiKeyConfigured())return;
        var draft=DreamEngine.PrepareSummaries(_memory.Work,DateTimeOffset.Now);
        if(draft==null)return;
        _dreamRunning=true;
        try
        {
            var response=await GeminiClient.DreamAsync(draft.Prompt,true,_lifetime.Token);
            if(_isExiting || !_settings.EnableChineseSummaries || !_settings.AutoEvolve)return;
            var next=MemoryStore.Clone(_memory);
            if(DreamEngine.CacheSummaries(next.Work,draft,response)==0)
            {
                foreach(var row in draft.Rows)next.Work.DeferredReviews["summary:"+row.Key]=DateTimeOffset.Now.AddDays(7);
                if(_store.Save(next))_memory=next;
                _summaryCheck=DateTime.UtcNow.AddMinutes(2);
                return;
            }
            if(!_store.Save(next)){ ShowStorageNotice(_store.Warning??"摘要保存失败"); return; }
            _memory=next;
            if(TabCoreMemory.IsChecked==true)RenderCurrentTab(false);
        }
        catch(Exception e)
        {
            _summaryCheck=DateTime.UtcNow.AddMinutes(30);
            FooterStatusText.Text="中文摘要暂缓 · "+DisclosureFilter.Clean(e.Message);
        }
        finally { _dreamRunning=false; }
    }

    private DateTime _prefDreamCheck;
    private async Task TryPreferenceBootstrapOrDreamAsync()
    {
        if(!_liveSources || _dreamRunning || _isUpdating || _manualPending || _isExiting || _isModalDialogOpen ||
            !_settings.EnableHistoryDream || !_settings.AutoEvolve || _store.ReadOnly ||
            DateTime.UtcNow<_prefDreamCheck)return;
        _prefDreamCheck=DateTime.UtcNow.AddMinutes(3);
        if(!GeminiClient.HasApiKeyConfigured())return;
        var now=DateTimeOffset.Now;
        var draft=DreamEngine.PrepareCrossAgentPreferences(_memory.Work,EnabledSources(),now);
        if(draft==null)return;
        _dreamRunning=true;
        try
        {
            var batch=await GeminiClient.DreamAsync(draft.Prompt,!draft.IsBootstrap,_lifetime.Token,preferences:true);
            if(_isExiting || !_settings.EnableHistoryDream || !_settings.AutoEvolve)return;
            var next=MemoryStore.Clone(_memory);
            if(!draft.Enabled.SequenceEqual(EnabledSources()))return;
            var added=DreamEngine.ApplyCrossAgentPreferences(next.Work,draft,batch,now);
            if(!_store.Save(next)){ShowStorageNotice(_store.Warning??"跨 Agent 偏好保存失败");return;}
            _memory=next;
            if(added>0)
            {
                FooterStatusText.Text=$"已自动整理 {added} 条个人偏好";
                _statusUntil=DateTimeOffset.Now.AddSeconds(12);
                if(TabCoreMemory.IsChecked==true)RenderCurrentTab(false);
            }
        }
        catch(Exception ex)
        {
            _prefDreamCheck=DateTime.UtcNow.AddMinutes(30);
            FooterStatusText.Text="个人偏好整理暂缓 · "+DisclosureFilter.Clean(ex.Message);
        }
        finally { _dreamRunning=false; }
    }
}
