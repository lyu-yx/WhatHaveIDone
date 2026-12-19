using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal enum ScanState { Complete, Partial, Unavailable }
internal sealed record NativeRule(string Group, string Key, string File, string Source, string Type,
    string Title, string Text, string Hash, string? Session, string? Copy)
{
    internal bool Global => Type is "user" or "global";
}

internal sealed class NativeScan
{
    public Dictionary<string,ScanState> Status { get; } = [];
    public List<NativeRule> Rules { get; } = [];
    internal bool Missing(UserPreference p) => p.OriginKey is string key &&
        Status.GetValueOrDefault(key.Split(':')[0],ScanState.Unavailable)==ScanState.Complete &&
        !Rules.Any(r=>r.Key==key);
}

internal static class AgentMemoryImporter
{
    internal static NativeScan Scan(string home, string? cage, string[] enabled)
    {
        var scan = new NativeScan();
        void Source(string group,string name,string root,bool topics)
        {
            if (!Directory.Exists(root)) { scan.Status[group]=ScanState.Unavailable; return; }
            // Cage is a bounded, possibly offline mirror. Absence is never proof of deletion.
            scan.Status[group]=group=="cage"?ScanState.Partial:ScanState.Complete;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories=group=="cage",
                    IgnoreInaccessible=false, AttributesToSkip=FileAttributes.ReparsePoint, MaxRecursionDepth=5 };
                IEnumerable<string> files = group switch
                {
                    "claude" => Directory.EnumerateDirectories(root,"*",options)
                        .SelectMany(dir=>Directory.EnumerateDirectories(dir,"memory",options))
                        .SelectMany(dir=>Directory.EnumerateFiles(dir,"*.md",options)),
                    "cage" => Directory.EnumerateFiles(root,"*.md",options),
                    _ => Directory.EnumerateFiles(root,group,options)
                };
                foreach(var path in files)
                {
                    if(Path.GetFileName(path).Equals("MEMORY.md",StringComparison.OrdinalIgnoreCase))continue;
                    try
                    {
                        if(new FileInfo(path).Length>256000) throw new InvalidDataException();
                        var raw=File.ReadAllText(path,new UTF8Encoding(false,true));
                        if(!PreferenceDistributor.TryStrip(raw,out var body))throw new InvalidDataException();
                        var key=group+":"+EvidenceIndex.Hash(Path.GetFullPath(path).ToUpperInvariant());
                        var rules=Parse(group,key,path,name,topics,body).ToArray();
                        scan.Rules.AddRange(rules);
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
                    { scan.Status[group]=ScanState.Partial; }
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            { scan.Status[group]=ScanState.Partial; }
        }
        if(enabled.Contains("Claude Code"))
        {
            Source("claude","Claude Code",Path.Combine(home,".claude","projects"),true);
            Source("CLAUDE.md","Claude Code",Path.Combine(home,".claude"),false);
            if(cage!=null)Source("cage","Claude · Cage",cage,true);
        }
        if(enabled.Contains("Codex"))Source("AGENTS.md","Codex",Path.Combine(home,".codex"),false);
        if(enabled.Contains("Antigravity"))Source("GEMINI.md","Antigravity",Path.Combine(home,".gemini"),false);
        return scan;
    }

    private static IEnumerable<NativeRule> Parse(string group,string key,string file,string source,bool topic,string raw)
    {
        string body=raw.Replace("\r\n","\n").Trim(), meta="";
        if(body.StartsWith("---\n",StringComparison.Ordinal))
        {
            int end=body.IndexOf("\n---",4,StringComparison.Ordinal);
            if(end<0)throw new InvalidDataException();
            meta=body[4..end];
            body=body[(end+4)..].Trim();
        }
        string Field(string field)=>Regex.Match(meta,@"(?mi)^[ \t]*"+field+@":[ \t]*(.*)$").Groups[1].Value.Trim().Trim('"','\'');
        var kind=topic?Field("type").ToLowerInvariant():"global";
        if(kind is not ("user" or "feedback" or "reference" or "project" or "global"))kind="unknown";
        var title=Field("name");
        if(title=="")title=Path.GetFileNameWithoutExtension(file);
        var sections=new List<(string Title,string Text)>();
        var content=new StringBuilder();
        bool fenced=false;
        foreach(var line in body.Split('\n'))
        {
            if(line.TrimStart().StartsWith("```")||line.TrimStart().StartsWith("~~~"))fenced=!fenced;
            if(!topic&&!fenced&&Regex.IsMatch(line,@"^#{1,2}\s+"))
            {
                if(content.Length>0)sections.Add((title,content.ToString().Trim()));
                title=line.TrimStart('#',' ').Trim();
                content.Clear();
            }
            else content.AppendLine(line);
        }
        sections.Add((title,content.ToString().Trim()));
        var ids=new HashSet<string>();
        foreach(var (heading,text) in sections)
        {
            if(text.Length==0)continue;
            var id=topic?key:key+":"+EvidenceIndex.Hash(heading);
            if(!ids.Add(id))throw new InvalidDataException();
            var safe=GeminiClient.RedactSecrets(text);
            var copy=Regex.Match(safe,@"(?:[A-Za-z]:[\\/]|/(?:home|mnt|Users)/)[^`\r\n""<>，。]+").Value.Trim();
            var clean=DisclosureFilter.Clean(safe).Trim();
            if(clean.Length==0)continue;
            yield return new(group,id,file,source,kind,DisclosureFilter.Clean(heading),clean,
                EvidenceIndex.Hash(kind+"\n"+heading+"\n"+safe),Field("originSessionId"),copy.Length>0?copy:null);
        }
    }

    internal static Direction? Match(NativeRule rule, Workspace w, IEnumerable<SessionRecord> sessions)
    {
        var active = w.Directions.Where(d => !d.Dormant).ToList();
        if (active.Count == 0) return null;

        var project = Path.GetDirectoryName(Path.GetDirectoryName(rule.File));
        var candidates = sessions.Where(s => s.Source == rule.Source).ToArray();
        var matches = candidates.Where(s => !string.IsNullOrEmpty(rule.Session) && s.RawSessionId == rule.Session).ToArray();
        if (matches.Length == 0)
            matches = candidates.Where(s => string.Equals(Path.GetDirectoryName(s.FilePath), project,
                StringComparison.OrdinalIgnoreCase)).ToArray();

        var dirs = active.Where(d => matches.Any(s => d.Sessions.Contains(s.Id))).Take(2).ToList();
        if (dirs.Count == 1) return dirs[0];

        // Fallback: unambiguous keyword match between project folder / rule title and active L3 scene names
        var probe = (Path.GetFileName(project ?? "") + " " + rule.Title + " " + (rule.Copy ?? "")).ToLowerInvariant();
        static bool HasAny(string haystack, params string[] keys) => keys.Any(k => haystack.Contains(k, StringComparison.OrdinalIgnoreCase));
        var keywordDirs = active.Where(d =>
        {
            var dn = d.Name.ToLowerInvariant();
            if (HasAny(probe, "thesis", "毕业论文", "论文", "答辩") && HasAny(dn, "论文", "答辩", "thesis")) return true;
            if (HasAny(probe, "raregen", "cvpr") && HasAny(dn, "raregen", "cvpr")) return true;
            if (HasAny(probe, "quant", "量化", "因子", "选股") && HasAny(dn, "量化", "因子", "选股", "quant")) return true;
            if (HasAny(probe, "whathaveidone", "focusdock", "悬浮窗") && HasAny(dn, "悬浮窗", "whathaveidone")) return true;
            if (HasAny(probe, "visa", "签证", "immi") && HasAny(dn, "签证", "visa")) return true;
            if (HasAny(probe, "基金", "进展报告") && HasAny(dn, "基金", "进展报告")) return true;
            return false;
        }).Take(2).ToList();
        return keywordDirs.Count == 1 ? keywordDirs[0] : null;
    }

    internal static bool Unchanged(Workspace w,NativeRule rule) =>
        w.Preferences.Any(p=>p.OriginKey==rule.Key && (p.OriginHash==rule.Hash||p.State==PreferenceState.Retired)) ||
        w.Facts.Any(f=>f.OriginKey==rule.Key&&f.Hash==rule.Hash);

    internal static bool Apply(Workspace w,NativeRule rule,string? scene,bool shared)
    {
        if(Unchanged(w,rule))return false;
        var existing=w.Preferences.FirstOrDefault(p=>p.OriginKey==rule.Key);
        var fact=w.Facts.FirstOrDefault(f=>f.OriginKey==rule.Key);
        if(scene!=null)
        {
            var d=w.Directions.FirstOrDefault(d=>d.Id==scene);
            if(d==null||existing!=null)return false;
            if(fact!=null)
            {
                if(fact.DirectionId!=scene)return false;
                w.Facts.Remove(fact);
                if(d.CurrentCopy==fact.Path && fact.Path!=rule.Copy)d.CurrentCopy=null;
            }
            var kind=rule.Type switch {"reference"=>"路径参考","project"=>"项目状态",_=>"场景规范"};
            w.Facts.Add(new(rule.Key,rule.Hash,d.Id,kind,rule.Title,rule.Text,rule.Source,rule.Copy,shared));
            d.Revision++;
            return true;
        }
        if(fact!=null || existing is {Locked:true} or {State:PreferenceState.Retired} ||
           w.Preferences.Any(p=>p!=existing && (p.Title.Equals(rule.Title,StringComparison.OrdinalIgnoreCase)||p.Rule==rule.Text)))
            return false;
        var pref=existing??new UserPreference{ OriginKey=rule.Key, OriginFile=rule.File };
        pref.Title=rule.Title;
        pref.Rule=rule.Text;
        pref.Category=Regex.IsMatch(rule.Title+rule.Text,"写作|回复|语气|语言")?"沟通偏好":
            Regex.IsMatch(rule.Title,"编码|代码|编程")?"编码风格":"工作习惯";
        pref.Source=rule.Source;
        pref.Shared=shared;
        pref.ReviewedHash=null;
        pref.IgnoreMissing=false;
        pref.OriginHash=rule.Hash;
        pref.UpdatedAt=DateTimeOffset.Now;
        pref.State=PreferenceState.Active;
        pref.ReviewReason="";
        if(existing==null)w.Preferences.Add(pref);
        return true;
    }
}
