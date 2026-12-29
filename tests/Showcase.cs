using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WhatHaveIDone;

// Render the actual WPF controls against synthetic data, without running application startup.
internal static partial class Program
{
    private static void Showcase(string scratch, string output)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/WhatHaveIDone;component/UI/Styles.xaml", UriKind.Relative)
        });
        ThemeManager.Apply(app.Resources, false, 1);
        var now = DateTimeOffset.Now;
        var data = new MemoryDocument
        {
            CurrentFocus = "为照片库加入离线搜索。索引已经建好，接下来验证中英文混合检索。",
            UpdatedAt = now.AddMinutes(-8), EvolutionCount = 24,
            Topics =
            [
                new() { TopicId="search", Title="照片库 · 离线搜索", Category="工程开发",
                    LastActivity=now, Sources=["Claude Code","Codex"], SessionCount=4,
                    DoneItems=["为标题、地点和拍摄日期建立索引"],
                    NextGoals=["验证中英文混合检索", "为无结果页面补充搜索建议"] },
                new() { TopicId="guide", Title="整理试用反馈", Category="日常工作",
                    LastActivity=now.AddMinutes(-30), Sources=["Antigravity"], SessionCount=2,
                    NextGoals=["汇总首批体验者的反馈"] }
            ]
        };
        PriorityBoard.Add(data, "补齐空相册的导入提示", "工程开发");
        PriorityBoard.Add(data, "验证中英文混合检索", "工程开发", "search");
        data.Work.Preferences = [
            new() {Category="沟通偏好",Title="技术说明",Source="Claude Code",Rule="先给一个能运行的例子，再解释参数。"},
            new() {Category="沟通偏好",Title="发布说明",Source="Codex",Rule="用简短的中文描述用户能看到的变化。"},
            new() {Category="工作习惯",Title="界面验收",Source="Antigravity",Rule="同时检查深浅主题和最小窗口，附上实际截图。"},
            new() {Category="编码风格",Title="测试用例",Source="Codex",Rule="修复问题前，先写能复现它的回归测试。"},
            new() {Category="编码风格",Title="提交范围",Source="Claude Code",Rule="一次提交只解决一个问题，方便回退。"}
        ];
        data.Work.Directions = [new() {Id="album", Name="照片库", LinkedTopicId="search", Progress=now}];
        data.Work.Facts = [new("a","photo","album","离线搜索","存储方式","使用 SQLite 保存本机检索索引。","Codex")];
        AtomicJson.Save(Path.Combine(scratch, "memory.json"), data);
        var window = new MainWindow(scratch);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(MainWindow).GetField(name, flags)!.SetValue(window,value);
        void Invoke(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window,args);
        Set("_isLoaded", true);
        string[] agents = ["Claude Code", "Codex", "Antigravity"];
        Set("_agentStatuses", agents.Select((a,i) => new AgentConnectionStatus(a,true,true,2,1,"","")).ToList());
        string[] titles = ["检查中文搜索结果的排序", "为标题和地点建立全文索引", "整理试用反馈", "相册的导入提示", "照片列表键盘操作", "核对照片元数据"];
        Set("_sessions", titles.Select((t,i) => new SessionRecord(i.ToString(),"",agents[i%3],t,"照片库","","",
            now.AddHours(-2),now.AddMinutes(-i*12),18,9,false,"",[])).ToList());
        Invoke("UpdateAgentChips");
        Invoke("UpdateFooterBadges");
        var root = (FrameworkElement)window.Content;
        const int width=444, height=784;
        window.Width=width;
        Invoke("UpdateHeaderLayout");

        BitmapSource View(RadioButton tab, bool dark)
        {
            ThemeManager.Apply(app.Resources, dark, 1);
            tab.IsChecked=true;
            Invoke("UpdateAgentChips");
            Invoke("RenderCurrentTab",false);
            window.ContentHost.BeginAnimation(UIElement.OpacityProperty,null);
            window.ContentHost.RenderTransform=Transform.Identity;
            return Render(root,width,height);
        }
        var focus=View(window.TabFocus,false);
        Set("_personalPage",true);
        var memory=View(window.TabCoreMemory,true);
        var board = new DrawingVisual();
        using (var ctx=board.RenderOpen())
        {
            var backdrop = new LinearGradientBrush(Color.FromRgb(222,235,255),Color.FromRgb(215,218,247),32);
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(237,241,255),.53));
            ctx.DrawRectangle(backdrop,null,new Rect(0,0,984,856));
            foreach (var (frame,x) in new[] { (focus,36), (memory,504) })
            {
                for (int i=1;i<=20;i++)
                {
                    var shade = new SolidColorBrush(Color.FromArgb((byte)(i<=7?2:1),30,48,92));
                    ctx.DrawRoundedRectangle(shade,null,new Rect(x-i,45-i,width+2*i,height+2*i),14+i,14+i);
                }
                ctx.DrawImage(frame,new Rect(x,36,width,height));
            }
        }
        Save(Render(board,984,856),"ui-showcase.png");
        Save(focus,"focus.png");
        Save(memory,"memory.png");
        Save(View(window.TabSessions,false),"sessions.png");
        Save(View(window.TabMindMap,false),"map.png");
        var hub=new MemoryHub(scratch,()=>data,()=>[],()=>"示例数据",()=>Task.CompletedTask,_=>false);
        hub.GridLog.ItemsSource=ClientReceipt.Clients.Select((id,i)=>new
        {
            Name=id, DisplayName=MemoryHub.ClientName(id),
            Event=i switch {0=>"增量更新",1=>"完整快照",2=>"无变化",9=>"MCP 读取",_=>"暂无记录"},
            Checked=i<3 || i==9 ? $"12-20 09:{48-i}:20":"—",
            Delivered=i<3 || i==9 ? $"12-20 09:{47-i*2}:10":"—",
            Version=i<3 || i==9 ? "5DC3AF09622008E11B02":"—"
        }).ToArray();
        hub.Status.Text="示例数据   ·   最近检查 09:48:20";
        var page=(FrameworkElement)hub.Content;
        Save(Render(page,836,640),"memory-hub.png");
        ThemeManager.Apply(app.Resources,true,1);
        Save(Render(page,620,480),"compact-hub.png");
        Children<TabControl>(page).Single().SelectedIndex=2;
        Save(Render(page,780,680),"devices.png");

        if (Environment.GetEnvironmentVariable("WHID_DEMO_FRAMES") == "1")
        {
            View(window.TabFocus, false);
            var todo=Children<Border>(root).First(b=>b.ToolTip as string=="完成这项待办");
            var frames=Directory.CreateDirectory(Path.Combine(output,"frames")).FullName;
            int index=0;
            void Record(int count)
            {
                for (int i=0; i<count; i++)
                {
                    var frame=new DispatcherFrame();
                    var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(32) };
                    timer.Tick+=(_,_)=>{timer.Stop(); frame.Continue=false;};
                    timer.Start();
                    Dispatcher.PushFrame(frame);
                    Save(Render(root,width,height,1), Path.Combine(frames,$"{index++:D3}.png"));
                }
            }
            Record(22);
            todo.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                { RoutedEvent=UIElement.MouseLeftButtonUpEvent });
            Record(8);
            // Detached visuals do not receive a real window's Loaded event.
            Invoke("RenderCurrentTab",false);
            Record(32);
            window.TabCoreMemory.IsChecked=true;
            Record(40);
            window.TabSessions.IsChecked=true;
            Record(32);
            Children<TextBox>(window.ContentHost).Single().Text="搜索";
            Record(28);
        }

        BitmapSource Render(Visual visual, int w, int h, int scale=2)
        {
            if (visual is FrameworkElement element)
            {
                element.Measure(new Size(w,h));
                element.Arrange(new Rect(0,0,w,h));
                element.UpdateLayout();
            }
            var bitmap = new RenderTargetBitmap(w*scale,h*scale,96*scale,96*scale,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
        void Save(BitmapSource bitmap, string name)
        {
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(output,name));
            png.Save(stream);
        }
    }
}
