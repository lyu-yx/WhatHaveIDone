using System.Text;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WhatHaveIDone;

internal static class IdeaTests
{
    // Measure input coverage only. No requests, no precomputed model output.
    public static void Coverage(string folder,bool implicitFact=false)
    {
        var file=Path.Combine(folder,"coverage-fixture.txt");
        var csv=new List<string>{"case,key_position,last_four,default_dream,manual_pick,sent_default"};
        int tail=0,auto=0,manual=0;
        for(int k=0;k<30;k++)
        {
            int position=1+(int)Math.Round(99.0*k/29);
            var w=new Workspace();
            var d=new Direction{Name="印刷流程",Goal="确定下次打样纸张",Projects=["demo"]};
            w.Directions.Add(d);
            var events=new List<Evidence>();
            using(var fs=File.Create(file))
            {
                for(int i=1;i<=100;i++)
                {
                    var text=i==position?(implicitFact?"以后都拿磨砂款，灯下看着舒服。":"决定不用亮面纸，因为反光。下次用哑光纸做对照。"):$"第{i}次调整图片边距，比较不同版面下的留白。";
                    var bytes=Encoding.UTF8.GetBytes(text);
                    events.Add(new(EvidenceIndex.Hash($"row-{i}"),fs.Position,bytes.Length,EvidenceIndex.Hash(text),
                        "user",DateTimeOffset.UnixEpoch.AddMinutes(i),text));
                    fs.Write(bytes);fs.WriteByte(10);
                }
            }
            var source=new Transcript(file,"demo","test","Codex","demo",events.ToArray());
            var hits=events.Select(e=>new Hit(source,e)).ToArray();
            var key=events[position-1];
            var draft=DreamEngine.Prepare(w,d,"demo",hits)!;
            bool a=events.TakeLast(4).Contains(key), b=draft.Hits.Any(h=>h.Entry==key);
            d.Materials.Add(key.Id);
            bool c=DreamEngine.Prepare(w,d,"demo",hits)!.Hits.Any(h=>h.Entry==key);
            csv.Add($"{k+1},{position},{a},{b},{c},{draft.Hits.Length}");
            tail+=a?1:0;auto+=b?1:0;manual+=c?1:0;
        }
        File.WriteAllLines(Path.Combine(folder,implicitFact?"implicit.csv":"coverage.csv"),csv);
        Console.WriteLine($"implicit={implicitFact} 30 input checks: last4={tail} auto={auto} manual={manual}");
    }
    public static void Run(string folder)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("/WhatHaveIDone;component/UI/Styles.xaml",UriKind.Relative)});
        ThemeManager.Apply(app.Resources,true,.88);
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            Console.WriteLine($"PASS {++checks} {label}");
        }
        for(int i=0;i<4;i++)
        {
            var (w,d,hits)=DreamReplay.Fixture(Path.Combine(folder,$"readback-{i}.txt"),i);
            var spec=DreamEngine.Prepare(w,d,"demo",hits)!;
            var batch=JsonSerializer.Deserialize<DreamEngine.Batch>(File.ReadAllText(Path.Combine(folder,$"reply-{i}.json")))!;
            var source=hits.First().Source;
            var before=ContextBuilder.Build(w,d,"demo");
            Check(DreamEngine.Stage(w,spec,batch)==3,$"case {i} loaded actual response");
            var draft=IdeaOutline.Build(w,d,"demo");
            Check(draft.Length==3 && draft.All(x=>x.Pending) && before==ContextBuilder.Build(w,d,"demo"),"draft readable, handoff unchanged");
            Check(draft.All(x=>x.Sources.Length>0&&x.Sources.All(id=>hits.Any(h=>h.Entry.Id==id&&h.Verified()))),"references resolve");
            Check(IdeaOutline.Build(w,d,"different").Length==0,"other project empty");
            if(i==1)
            {
                var session=new SessionRecord("demo","demo","Codex","材料实验","传感器封装","sandbox",source.File,
                    DateTimeOffset.Now,DateTimeOffset.Now,5,2,false,"",[]);
                var project=EvidenceIndex.Project(session);
                EvidenceIndex.Update(source.File,session,source.Rows.ToList(),false);
                var sample=MemoryStore.Clone(new(){Work=w}).Work;
                sample.Directions[0].Projects=[project];
                sample.Pending=sample.Pending.Select(p=>p with{Project=project}).ToList();
                var detail=new DirectionWindow(sample,new(),["Codex"],()=>{});
                var layout=(FrameworkElement)detail.Content;
                layout.Measure(new Size(994,945));layout.Arrange(new Rect(0,0,994,945));layout.UpdateLayout();
                var image=new RenderTargetBitmap(994,945,96,96,PixelFormats.Pbgra32);
                image.Render(layout);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var file=File.Create(Path.Combine(folder,"idea.png"));
                png.Save(file);
                detail.Close();
            }
            foreach(var p in w.Pending.ToArray())
                ChangeValidator.Apply(w,w.Pending.Single(x=>x.Key==p.Key),hits);
            var reopened=MemoryStore.Clone(new(){Work=w}).Work;
            var lines=IdeaOutline.Build(reopened,reopened.Directions.First(),"demo");
            Check(lines.Length==3 && lines.All(x=>!x.Pending&&x.Reason?.Length>0),"reloaded reasons");
            Check(ContextBuilder.Build(w,d,"demo")!=before,"handoff updated");
            Check(DreamEngine.Prepare(w,d,"demo",hits)==null,"no repeated request");
            if(i==3)Check(!spec.Prompt.Contains("背景图")&&spec.Hits.Length==4,"selected 4 of 100");
        }
    }
}
