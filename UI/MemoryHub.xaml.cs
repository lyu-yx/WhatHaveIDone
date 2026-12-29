using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Tasks;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private bool _exchangeBusy;
    private PeerSnapshot[] _peers=[];
    private string _exchangeStatus="未同步";
    private readonly DispatcherTimer _exchangeTimer=new(){Interval=TimeSpan.FromMinutes(1)};
    private void StartExchange()
    {
        if(!_liveSources || _store.ReadOnly)return;
        _exchangeTimer.Tick+=async (_,_)=>await ExchangeNow();
        _exchangeTimer.Start();
        Closed+=(_,_)=>_exchangeTimer.Stop();
    }
    private async Task ExchangeNow()
    {
        if(_exchangeBusy)return;
        _exchangeBusy=true;
        try
        {
            var w=new Workspace{Preferences=_memory.Work.Preferences.Select(p=>new UserPreference
                {Title=p.Title,Rule=p.Rule,Enabled=p.Enabled,Shared=p.Shared,State=p.State,Source=p.Source,OriginKey=p.OriginKey}).ToList()};
            _peers=await Task.Run(()=>MemoryExchange.Sync(DataDir,w));
            _exchangeStatus=$"最近检查 {DateTime.Now:HH:mm:ss}    收到 {_peers.Length} 份外部快照";
        }
        catch(Exception e){_peers=[];_exchangeStatus="同步未完成 · "+e.Message;}
        finally{_exchangeBusy=false;}
    }
    private void OpenMemoryHub(object sender,RoutedEventArgs e)
    {
        var hub=new MemoryHub(DataDir,()=>_memory,()=>_peers,()=>_exchangeStatus,ExchangeNow,commit=>{
            var next=MemoryStore.Clone(_memory);
            if(!commit(next)||!_store.Save(next))return false;
            _memory=next;
            RenderCurrentTab(animateFade:false);
            return true;
        }){Owner=this};
        hub.ShowDialog();
    }
}

public partial class MemoryHub : Window
{
    internal static void ShowStandalone()
    {
        var store=new MemoryStore(AutoMemory.Root);
        var mode = AtomicJson.Load<AppSettings>(Path.Combine(store.Folder, "settings.json"))?.ThemeMode;
        bool dark = mode == "Dark";
        if (mode is not ("Dark" or "Light"))
        {
            try
            {
                dark = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) is 0;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Standalone mode can still open with the light palette.
            }
        }
        ThemeManager.Apply(Application.Current.Resources, dark, 1);
        var doc=store.ReloadLatest();
        if(doc==null){MessageBox.Show("没有可读取的记忆快照。请先运行主程序。");return;}
        PeerSnapshot[] incoming=[];
        string message="";
        async Task Refresh()
        {
            try
            {
                var latest=store.ReloadLatest()??throw new IOException("记忆库正忙");
                doc=latest;
                incoming=await Task.Run(()=>MemoryExchange.Sync(store.Folder,latest.Work));
                message=$"最近检查 {DateTime.Now:HH:mm:ss}    收到 {incoming.Length} 份外部快照";
            }
            catch(Exception ex){incoming=[];message=ex.Message;}
        }
        var panel=new MemoryHub(store.Folder,()=>doc,()=>incoming,()=>message,Refresh,apply=>{
            var next=MemoryStore.Clone(doc);
            if(!apply(next)||!store.Save(next))return false;
            doc=next;
            MemoryStore.NotifyExternalChange();
            return true;
        });
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMinutes(1)};
        timer.Tick+=async (_,_)=>await panel.RefreshHub();
        timer.Start();
        try{panel.ShowDialog();}finally{timer.Stop();}
    }
    private readonly string folder;
    private readonly Func<MemoryDocument> current;
    private readonly Func<PeerSnapshot[]> peers;
    private readonly Func<string> status;
    private readonly Func<Task> sync;
    private readonly Func<Func<MemoryDocument,bool>,bool> commit;
    internal MemoryHub(string folder,Func<MemoryDocument> current,Func<PeerSnapshot[]> peers,Func<string> status,
        Func<Task> sync,Func<Func<MemoryDocument,bool>,bool> commit)
    {
        this.folder=folder;this.current=current;this.peers=peers;this.status=status;this.sync=sync;this.commit=commit;
        InitializeComponent();
        GridLog.SizeChanged += (_, e) =>
        {
            // Every row also exposes its full version on the client tooltip.
            GridLog.Columns[4].Visibility = e.NewSize.Width < 660 ? Visibility.Collapsed : Visibility.Visible;
        };
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        timer.Tick+=(_,_)=>Log();
        Loaded+=async (_,_)=>{timer.Start();await RefreshHub();};
        Closed+=(_,_)=>timer.Stop();
    }
    private void PageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && e.OriginalSource == sender && sender is TabControl { SelectedContent: FrameworkElement page })
            Motion.Reveal(page);
    }

    internal static string ClientName(string id) => id switch
    {
        "claude" => "Claude Code", "codex" => "Codex", "antigravity" => "Antigravity",
        "cursor" => "Cursor", "gemini" => "Gemini", "windsurf" => "Windsurf",
        "copilot" => "Copilot", "opencode" => "OpenCode", "mcp" => "MCP", "cage" => "Cage",
        _ => id
    };

    private void Log()
    {
        string At(DateTimeOffset? value)=>value?.LocalDateTime.ToString("MM-dd HH:mm:ss")??"—";
        GridLog.ItemsSource=ClientReceipt.Clients.Select(id=>{
            var r=ClientReceipt.Read(folder,id);
            string version = r?.Version ?? "—";
            return new
            {
                Name = id, DisplayName = ClientName(id), Event = r?.Status ?? ClientReceipt.Configuration(id),
                Checked = At(r?.Checked), Delivered = At(r?.Delivered), Version = version,
                Detail = r == null ? "未收到运行回执" : $"最近检查 · {r.BuildLabel}\n同步指纹 · {version}"
            };
        }).ToArray();
    }
    private async void RefreshClick(object sender,RoutedEventArgs e)=>await RefreshHub();
    private async void CageClick(object sender,RoutedEventArgs e)
    {
        if(!File.Exists(AutoMemory.CageTarget)){Status.Text="未指定本机 Cage 虚拟机。";return;}
        var start=DateTimeOffset.Now;
        Status.Text="正在连接 Cage…";
        await Task.Run(()=>AutoMemory.RefreshCage(null));
        await RefreshHub();
        var receipt=ClientReceipt.Read(folder,"cage");
        Status.Text=receipt!=null && receipt.Checked>=start ? receipt.Status : "尚未收到 Cage 回执，请确认虚拟机已启动。";
    }
    private bool refreshing;
    private async Task RefreshHub()
    {
        if(refreshing)return;
        refreshing=true;
        try{await RefreshCore();}
        catch(Exception ex){Status.Text="刷新失败 · "+ex.Message;}
        finally{refreshing=false;}
    }
    private async Task RefreshCore()
    {
        Log();
        await sync();
        Status.Text=status();
        try{Location.Text=File.Exists(MemoryExchange.Config(folder))?File.ReadAllText(MemoryExchange.Config(folder)):"尚未启用";}
        catch(IOException){Location.Text="配置不可读";}
        Reviews.Children.Clear();
        int count=0;
        Brush ColorOf(string name) => (Brush)FindResource(name + "Brush");
        void CreateCard(string badgeText,string title,out StackPanel body)
        {
            body=new StackPanel();
            var header=new DockPanel{Margin=new Thickness(0,0,0,10)};
            var pill=new Border{
                Background=ColorOf("MemoryPaper"),CornerRadius=new CornerRadius(6),Padding=new Thickness(10,3,10,3),Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                Child=new TextBlock{Text=badgeText,FontSize=11,FontWeight=FontWeights.SemiBold,Foreground=ColorOf("Accent")}
            };
            DockPanel.SetDock(pill,Dock.Right);
            header.Children.Add(pill);
            header.Children.Add(new TextBlock{Text=title,FontSize=14.5,FontWeight=FontWeights.Bold,Foreground=ColorOf("TextPrimary"),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            body.Children.Add(header);
            var card=new Border{
                Background=ColorOf("SurfaceSubtle"),CornerRadius=new CornerRadius(12),Padding=new Thickness(18,16,18,14),Margin=new Thickness(0,0,0,14),
                Child=body
            };
            Reviews.Children.Add(card);
        }
        void ActionButton(WrapPanel panel,string text,Func<MemoryDocument,bool> decide,bool primary=false)
        {
            var button=new Button{Content=text};
            if(primary && TryFindResource("HubPrimaryButton") is Style style)button.Style=style;
            button.Click+=async (_,_)=>{
                if(!commit(decide)){Status.Text="条目受保护或版本已变化，请刷新后核对。";return;}
                await RefreshHub();
            };
            panel.Children.Add(button);
        }
        var work=current().Work;
        foreach(var group in work.Preferences.Where(p=>p.Visible).GroupBy(p=>p.Title.Trim(),StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Select(p=>p.Rule.Trim()).Distinct().Count()>1))
        {
            count++;
            var ids=group.Select(p=>p.Id).ToArray();
            var versions=group.Select(MemoryFocus.Revision).ToArray();
            CreateCard("同名冲突",group.Key,out var cardBody);
            foreach(var pref in group)
            {
                var option=new Border{
                    Background=ColorOf("DialogFieldBg"),CornerRadius=new CornerRadius(12),Padding=new Thickness(14,11,14,10),Margin=new Thickness(0,4,0,6)
                };
                var optStack=new StackPanel();
                optStack.Children.Add(new TextBlock{Text=pref.Source,FontSize=11.5,FontWeight=FontWeights.SemiBold,Foreground=ColorOf("TextMuted"),Margin=new Thickness(0,0,0,3)});
                optStack.Children.Add(new TextBlock{Text=pref.Rule,TextWrapping=TextWrapping.Wrap,Foreground=ColorOf("TextPrimary"),Margin=new Thickness(0,0,0,8)});
                var panel=new WrapPanel();
                ActionButton(panel,"采用这条，停用其他同名项",doc=>{
                    var rows=doc.Work.Preferences.Where(p=>p.Visible&&p.Title.Trim().Equals(group.Key,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(!rows.Select(p=>p.Id).SequenceEqual(ids)||!rows.Select(MemoryFocus.Revision).SequenceEqual(versions)||
                       rows.Any(p=>p.Id!=pref.Id&&p.Locked))return false;
                    foreach(var p in rows.Where(p=>p.Id!=pref.Id))p.Enabled=false;
                    return true;
                },primary:true);
                optStack.Children.Add(panel);
                option.Child=optStack;
                cardBody.Children.Add(option);
            }
        }
        foreach(var item in MemoryExchange.Review(work,peers()).DistinctBy(x=>x.Key).Take(100))
        {
            count++;
            var badge=item.Direction==null?"共享建议":"项目笔记";
            CreateCard(badge,item.Incoming.Title+" · "+item.Source,out var cardBody);
            if(item.Local!=null)
            {
                cardBody.Children.Add(new Border{
                    Background=ColorOf("MemoryPaper"),CornerRadius=new CornerRadius(10),Padding=new Thickness(12,8,12,8),Margin=new Thickness(0,0,0,6),
                    Child=new TextBlock{Text="当前："+item.Local,TextWrapping=TextWrapping.Wrap,Foreground=ColorOf("TextMuted"),FontSize=12.5}
                });
            }
            cardBody.Children.Add(new Border{
                Background=ColorOf("DialogFieldBg"),CornerRadius=new CornerRadius(11),Padding=new Thickness(13,10,13,10),Margin=new Thickness(0,0,0,10),
                Child=new TextBlock{Text="建议："+item.Incoming.Rule,TextWrapping=TextWrapping.Wrap,Foreground=ColorOf("TextPrimary"),FontSize=13}
            });
            var panel=new WrapPanel();
            ActionButton(panel,item.Direction==null?"采纳为共享偏好":"加入项目记忆",doc=>MemoryExchange.Decide(doc,item,true),primary:true);
            ActionButton(panel,"忽略本次建议",doc=>MemoryExchange.Decide(doc,item,false));
            cardBody.Children.Add(panel);
        }
        ReviewTab.Header=count>0?$"待核对 ({count})":"待核对";
        if(count==0)
        {
            Reviews.Children.Add(new Border{
                Background=ColorOf("SurfaceSubtle"),CornerRadius=new CornerRadius(18),Padding=new Thickness(28,36,28,36),
                Child=new StackPanel{
                    HorizontalAlignment=HorizontalAlignment.Center,
                    Children={
                        new Border{
                            Width=42,Height=42,CornerRadius=new CornerRadius(14),Background=ColorOf("AccentSoft"),Margin=new Thickness(0,0,0,12),
                            Child=new TextBlock{Text="✓",FontSize=20,FontWeight=FontWeights.Bold,Foreground=ColorOf("Accent"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}
                        },
                        new TextBlock{Text="当前没有待处理的冲突或建议",FontSize=15,FontWeight=FontWeights.Bold,Foreground=ColorOf("TextPrimary"),HorizontalAlignment=HorizontalAlignment.Center},
                        new TextBlock{Text="跨设备偏好更新、虚拟机回传与历史提炼建议都会汇总在这里等待你审批。",FontSize=12.5,Foreground=ColorOf("TextMuted"),Margin=new Thickness(0,6,0,0),TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Center}
                    }
                }
            });
        }
    }
    private async void Choose(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择私人同步目录"};
        if(dialog.ShowDialog(this)!=true)return;
        var preview=MemoryExchange.Export(current().Work,"preview");
        if(MessageBox.Show(this,$"将 {preview.Items.Length} 条偏好以明文写入 {dialog.FolderName}。仅选择你信任的目录。继续吗？","开启同步",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{File.WriteAllText(MemoryExchange.Config(folder),dialog.FolderName);await RefreshHub();}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private async void Disable(object sender,RoutedEventArgs e)
    {
        try{File.Delete(MemoryExchange.Config(folder));await RefreshHub();}
        catch(Exception ex){Status.Text=ex.Message;}
    }
}
