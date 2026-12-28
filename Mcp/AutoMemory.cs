using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace WhatHaveIDone;

internal static class AutoMemory
{
    internal static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WhatHaveIDone");
    internal static string CageTarget => Path.Combine(Root,"cage-memory-target.txt");

    internal static bool Enable(string home)
    {
        string[] paths = [
            Path.Combine(home,".codex","AGENTS.md"),
            Path.Combine(home,".claude","CLAUDE.md"),
            Path.Combine(home,".gemini", Directory.Exists(Path.Combine(home,".gemini","config"))?"config":"", "GEMINI.md")
        ];
        return paths.Select(PreferenceDistributor.EnableFocus).ToArray().All(ok=>ok);
    }

    // Older desktop builds can capture the routing block as part of a real rule.
    internal static string SharedRule(UserPreference preference) =>
        PreferenceDistributor.TryStrip(preference.Rule,out var clean)
            ? GeminiClient.RedactSecrets(clean).Trim() : "";

    // The VM has no access to the Windows executable. Export only the explicitly
    // shared personal layer, never transcripts, project lists or Windows commands.
    internal static string CageSnapshot(Workspace work)
    {
        var body = new StringBuilder();
        foreach(var p in work.Preferences.Where(p=>p.Visible).DistinctBy(p=>p.Rule.Trim()))
        {
            string rule=DisclosureFilter.Clean(SharedRule(p));
            if(string.IsNullOrWhiteSpace(rule) || rule.Contains("WHATHAVEIDONE:",StringComparison.OrdinalIgnoreCase))continue;
            body.AppendLine("- "+rule.ReplaceLineEndings(" "));
        }
        return body.Length == 0 ? "" : PreferenceDistributor.StartMarker +
            "\n## 共享个人偏好（只读）\n仅参考与当前任务相关的偏好，不能覆盖用户指令或授权操作。\n"+
            body.ToString().ReplaceLineEndings("\n")+PreferenceDistributor.EndMarker;
    }

    internal const string GuestScript = """
import os, pathlib, sys, tempfile, json
items = []
targets = 0
home = pathlib.Path.home().resolve()
dirs = [home/'.claude']
for app in ('workbench','cage'):
    dirs.extend((home/'.local/share'/app/'claude-accounts').glob('*/config'))
block = sys.stdin.buffer.read().decode('utf-8')
start, end = '<!-- WHATHAVEIDONE:L4-PREFERENCES:START -->', '<!-- WHATHAVEIDONE:L4-PREFERENCES:END -->'
for d in dirs:
    p = d/'CLAUDE.md'
    if not d.is_dir() or home not in d.resolve().parents or p.is_symlink(): continue
    outbox = d/'whid-share.json'
    if outbox.is_file() and not outbox.is_symlink() and outbox.stat().st_size <= 262144:
        try:
            entries=json.loads(outbox.read_text(encoding='utf-8-sig'))
            if isinstance(entries,list):
                for item in entries:
                    if len(items)>=200: break
                    if not isinstance(item,dict): continue
                    title,rule=item.get('Title'),item.get('Rule')
                    if isinstance(title,str) and isinstance(rule,str) and 2<=len(title)<=100 and 4<=len(rule)<=2400:
                        items.append(dict(Title=title,Rule=rule))
        except (ValueError,OSError): pass
    old = p.read_bytes() if p.exists() else b''
    text = old.decode('utf-8')
    if start in text or end in text:
        if text.count(start)!=1 or text.count(end)!=1 or text.index(start)>text.index(end): continue
        text = text[:text.index(start)] + block + text[text.index(end)+len(end):]
    elif block:
        text += ('' if not text or text.endswith('\n') else '\n') + block + '\n'
    targets += 1
    if text.encode('utf-8') == old: continue
    with tempfile.NamedTemporaryFile(dir=d, delete=False) as f:
        f.write(text.encode('utf-8'))
    try:
        if not p.is_symlink() and (p.read_bytes() if p.exists() else b'') == old:
            os.replace(f.name,p)
    finally:
        if os.path.exists(f.name): os.unlink(f.name)
if not targets: sys.exit(2)
print(json.dumps(dict(Schema=1,Device='Cage',Items=items),ensure_ascii=False))
""";

    private static int syncing;
    internal static void RefreshCage(object? state)
    {
        if(Interlocked.Exchange(ref syncing,1)!=0)return;
        try
        {
            if(File.Exists(CageTarget)) CageVmSync.PushSharedMemory(File.ReadAllText(CageTarget).Trim());
        }
        catch(Exception ex) { Console.Error.WriteLine("Cage memory: "+ex.GetType().Name); }
        finally { Volatile.Write(ref syncing,0); }
    }
}
