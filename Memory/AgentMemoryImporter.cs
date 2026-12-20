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
    public Dictionary<string, ScanState> Status { get; } = [];
    public HistoryBatch? History { get; set; }
    public List<NativeRule> Rules { get; } = [];
    internal bool Missing(UserPreference p) => p.OriginKey is string key && MissingKey(key);
    internal bool MissingKey(string key) =>
        Status.GetValueOrDefault(key.Split(':')[0], ScanState.Unavailable) == ScanState.Complete &&
        !Rules.Any(r => r.Key == key);
}

internal sealed record AutoSyncResult(int AddedL4, int UpdatedL4, int AddedL3, int UpdatedL3, int CreatedScenes, int ExitFlagged)
{
    public bool AnyChange => AddedL4 + UpdatedL4 + AddedL3 + UpdatedL3 + CreatedScenes + ExitFlagged > 0;
}

internal static class AgentMemoryImporter
{
    internal static NativeScan Scan(string home, string? cage, string[] enabled)
    {
        var scan = new NativeScan();

        void Source(string group, string name, string root, bool topics, string? patternOverride = null)
        {
            if (!Directory.Exists(root)) { scan.Status[group] = ScanState.Unavailable; return; }
            // Cage is a bounded, possibly offline mirror. Absence is never proof of deletion.
            scan.Status[group] = group == "cage" ? ScanState.Partial : ScanState.Complete;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = group is "cage" or "codex-mem" or "codex-proj",
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    MaxRecursionDepth = group == "cage" ? 5 : 3
                };
                IEnumerable<string> files = group switch
                {
                    "claude" => Directory.EnumerateDirectories(root, "*", options)
                        .SelectMany(dir => Directory.EnumerateDirectories(dir, "memory", options))
                        .SelectMany(dir => Directory.EnumerateFiles(dir, "*.md", options)),
                    "cage" => Directory.EnumerateFiles(root, "*.md", options),
                    "codex-mem" => Directory.EnumerateFiles(root, "*.md", options),
                    "codex-proj" => Directory.EnumerateFiles(root, "AGENTS.md", options),
                    _ => Directory.EnumerateFiles(root, patternOverride ?? group, options)
                };
                foreach (var path in files)
                {
                    if (Path.GetFileName(path).Equals("MEMORY.md", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if (new FileInfo(path).Length > 256000) throw new InvalidDataException();
                        var raw = File.ReadAllText(path, new UTF8Encoding(false, true));
                        if (!PreferenceDistributor.TryStrip(raw, out var body)) throw new InvalidDataException();
                        var key = group + ":" + EvidenceIndex.Hash(Path.GetFullPath(path).ToUpperInvariant());
                        var rules = Parse(group, key, path, name, topics, body).ToArray();
                        scan.Rules.AddRange(rules);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
                    {
                        scan.Status[group] = ScanState.Partial;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                scan.Status[group] = ScanState.Partial;
            }
        }

        void ScanCodexAutomations(string root)
        {
            if (!Directory.Exists(root)) return;
            scan.Status["codex-auto"] = ScanState.Complete;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var toml = Path.Combine(dir, "automation.toml");
                    if (!File.Exists(toml)) continue;
                    try
                    {
                        if (new FileInfo(toml).Length > 256000) continue;
                        var raw = File.ReadAllText(toml, new UTF8Encoding(false, true));
                        if (ReadTomlString(raw, "status") != "ACTIVE") continue;
                        var nameVal = ReadTomlString(raw, "name");
                        var promptVal = ReadTomlString(raw, "prompt");
                        if (string.IsNullOrWhiteSpace(nameVal) || string.IsNullOrWhiteSpace(promptVal)) continue;

                        var safePrompt = GeminiClient.RedactSecrets(promptVal);
                        var copy = ExtractPath(safePrompt);
                        var cleanText = DisclosureFilter.Clean(safePrompt).Trim();
                        if (cleanText.Length > 360) cleanText = cleanText[..359] + "…";
                        if (cleanText.Length < 8) continue;

                        var cleanTitle = DisclosureFilter.Clean(nameVal).Trim();
                        var key = "codex-auto:" + EvidenceIndex.Hash(Path.GetFullPath(toml).ToUpperInvariant());
                        scan.Rules.Add(new NativeRule(
                            "codex-auto", key, toml, "Codex", "project",
                            cleanTitle, cleanText,
                            EvidenceIndex.Hash("project\n" + cleanTitle + "\n" + safePrompt),
                            null, copy));
                    }
                    catch { scan.Status["codex-auto"] = ScanState.Partial; }
                }
            }
            catch { scan.Status["codex-auto"] = ScanState.Partial; }
        }

        if (enabled.Contains("Claude Code"))
        {
            Source("claude", "Claude Code", Path.Combine(home, ".claude", "projects"), true);
            Source("CLAUDE.md", "Claude Code", Path.Combine(home, ".claude"), false);
            if (cage != null) Source("cage", "Claude · Cage", cage, true);
        }
        if (enabled.Contains("Codex"))
        {
            Source("AGENTS.md", "Codex", Path.Combine(home, ".codex"), false);
            var codexMem = Path.Combine(home, ".codex", "memories");
            if (Directory.Exists(codexMem)) Source("codex-mem", "Codex", codexMem, true);
            var codexProj = Path.Combine(home, ".codex", ".chatgpt-projects");
            if (Directory.Exists(codexProj)) Source("codex-proj", "Codex", codexProj, true);
            ScanCodexAutomations(Path.Combine(home, ".codex", "automations"));
        }
        if (enabled.Contains("Antigravity"))
        {
            var agConfig = Path.Combine(home, ".gemini", "config");
            if (File.Exists(Path.Combine(agConfig, "GEMINI.md")))
                Source("GEMINI-config", "Antigravity", agConfig, false, "GEMINI.md");
            Source("GEMINI.md", "Antigravity", Path.Combine(home, ".gemini"), false);
        }
        return scan;
    }

    private static string ReadTomlString(string toml, string field)
    {
        var m = Regex.Match(toml, @"(?m)^[ \t]*" + Regex.Escape(field) + @"[ \t]*=[ \t]*""((?:[^""\\]|\\.)*)""");
        if (!m.Success) return "";
        return m.Groups[1].Value
            .Replace("\\n", "\n")
            .Replace("\\r", "")
            .Replace("\\t", " ")
            .Replace("\\\"", "\"")
            .Replace("\\\\", "\\")
            .Trim();
    }

    private static string? ExtractPath(string text)
    {
        var copy = Regex.Match(text, @"(?:[A-Za-z]:[\\/]|/(?:home|mnt|Users)/)[^`\r\n""<>，。]+").Value.Trim();
        return copy.Length > 0 ? copy : null;
    }

    private static IEnumerable<NativeRule> Parse(string group, string key, string file, string source, bool topic, string raw)
    {
        string body = raw.Replace("\r\n", "\n").Trim(), meta = "";
        if (body.StartsWith("---\n", StringComparison.Ordinal))
        {
            int end = body.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end < 0) throw new InvalidDataException();
            meta = body[4..end];
            body = body[(end + 4)..].Trim();
        }
        string Field(string field) => Regex.Match(meta, @"(?mi)^[ \t]*" + field + @":[ \t]*(.*)$").Groups[1].Value.Trim().Trim('"', '\'');
        var kind = topic ? Field("type").ToLowerInvariant() : "global";
        if (group == "codex-proj") kind = "project";
        if (kind is not ("user" or "feedback" or "reference" or "project" or "global")) kind = "unknown";
        var title = Field("name");
        if (title == "") title = Path.GetFileNameWithoutExtension(file);
        if (group == "codex-proj")
        {
            var projName = Regex.Match(body, @"ChatGPT project\s+[“""']([^”""'\r\n]+)[”""']").Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(projName)) title = projName;
        }

        var sections = new List<(string Title, string Text)>();
        var content = new StringBuilder();
        bool fenced = false;
        foreach (var line in body.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```") || line.TrimStart().StartsWith("~~~")) fenced = !fenced;
            if (!topic && !fenced && Regex.IsMatch(line, @"^#{1,2}\s+"))
            {
                if (content.Length > 0) sections.Add((title, content.ToString().Trim()));
                title = line.TrimStart('#', ' ').Trim();
                content.Clear();
            }
            else content.AppendLine(line);
        }
        sections.Add((title, content.ToString().Trim()));
        var ids = new HashSet<string>();
        foreach (var (heading, text) in sections)
        {
            if (text.Length == 0) continue;
            var id = topic ? key : key + ":" + EvidenceIndex.Hash(heading);
            if (!ids.Add(id)) throw new InvalidDataException();
            var safe = GeminiClient.RedactSecrets(text);
            var copy = ExtractPath(safe);
            var clean = DisclosureFilter.Clean(safe).Trim();
            clean=Regex.Replace(clean,@"[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}", "[邮箱]");
            if (clean.Length == 0) continue;
            yield return new(group, id, file, source, kind, DisclosureFilter.Clean(heading), clean,
                EvidenceIndex.Hash(kind + "\n" + heading + "\n" + safe), Field("originSessionId"), copy);
        }
    }

    private static string? OriginRoot(NativeRule rule,IReadOnlyList<SessionRecord> sessions)
    {
        if(rule.Group is not ("claude" or "cage"))return null;
        var folder=Path.GetDirectoryName(Path.GetDirectoryName(rule.File));
        var local=sessions.Where(s=>s.Source==rule.Source && !s.IsIndexOnly &&
            string.Equals(Path.GetDirectoryName(s.FilePath),folder,StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact=local.Where(s=>!string.IsNullOrEmpty(rule.Session)&&s.RawSessionId==rule.Session).ToArray();
        var roots=(exact.Length>0?exact:local).Select(s=>ProjectScope.DirectoryKey(s.WorkingDirectory))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return roots.Length==1?roots[0]:null;
    }

    private static Direction? Match(NativeRule rule, Workspace w, IReadOnlyList<SessionRecord> sessions,
        out string? unboundRoot)
    {
        unboundRoot=null;
        var folder=Path.GetDirectoryName(Path.GetDirectoryName(rule.File));
        var local=sessions.Where(s=>s.Source==rule.Source && !s.IsIndexOnly).ToArray();
        var original=local.Where(s=>!string.IsNullOrWhiteSpace(rule.Session)&&s.RawSessionId==rule.Session).ToArray();
        var related=local.Where(s=>rule.Group is "claude" or "cage" &&
            string.Equals(Path.GetDirectoryName(s.FilePath),folder,StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach(var set in new[]{original,related})
        {
            var owners=w.Directions.Where(d=>d.LinkedTopicId!=null && set.Any(s=>d.Sessions.Contains(s.Id))).ToArray();
            if(owners.Length!=0)return owners.Length==1 && !owners[0].Dormant ? owners[0] : null;
        }
        var paths=(original.Length>0?original:related).Select(s=>ProjectScope.DirectoryKey(s.WorkingDirectory))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(paths.Length!=1)return null;
        var root=paths[0];
        var matches=w.Directions.Where(d=>d.WorkspaceRoots.Contains(root,StringComparer.OrdinalIgnoreCase)).ToArray();
        if(matches.Length==0 && !SessionReader.IsNoisyFolderName(Path.GetFileName(root)))unboundRoot=root;
        return matches.Length==1 && !matches[0].Dormant?matches[0]:null;
    }

    internal static bool Unchanged(Workspace w, NativeRule rule) =>
        w.Preferences.Any(p => p.OriginKey == rule.Key && (p.OriginHash == rule.Hash || p.State == PreferenceState.Retired)) ||
        w.Facts.Any(f => f.OriginKey == rule.Key && f.Hash == rule.Hash);

    internal static string InferCategory(NativeRule rule)
    {
        var probe = rule.Title + " " + rule.Text;
        if (Regex.IsMatch(probe, @"Google Drive|Colab|GPU|TPU|GCP|Credit|Gemini API|算力|云端|密钥|x-goog-api-key", RegexOptions.IgnoreCase))
            return "工具与算力";
        if (Regex.IsMatch(probe, @"写作|回复|语气|语言|风格|phrasing|flavor|punctuation|wording|AI\s*味|中文|周报", RegexOptions.IgnoreCase))
            return "沟通偏好";
        if (Regex.IsMatch(probe, @"编码|代码|编程|git|test|build|架构|重构", RegexOptions.IgnoreCase))
            return "编码风格";
        return "工作习惯";
    }

    /// <summary>
    /// Zero-touch autonomous federation sync: mirrors how SessionReader automatically aggregates sessions.
    /// Automatically ingests & layers discovered Claude / Antigravity / Codex / Cage memories into L4 & L3,
    /// updates unlocked entries in-place when upstream files change, and flags missing sources on complete scans.
    /// Respects Locked and Retired entries strictly.
    /// </summary>
    internal static AutoSyncResult AutoSync(MemoryDocument doc, NativeScan scan, IReadOnlyList<SessionRecord> sessions)
    {
        var w = doc.Work;
        int addedL4 = 0, updatedL4 = 0, addedL3 = 0, updatedL3 = 0, createdScenes = 0, exitFlagged = 0;

        foreach (var rule in scan.Rules)
        {
            if (rule.Type=="unknown")continue;
            var retired=w.RetiredFacts.FirstOrDefault(f=>f.Fact.OriginKey==rule.Key);
            if(retired!=null)
            {
                if(retired.Reason!="来源已移除"||!w.Directions.Any(d=>d.Id==retired.Fact.DirectionId))continue;
                w.Facts.Add(retired.Fact);
                w.RetiredFacts.Remove(retired);
                updatedL3++;
            }

            var existingPref = w.Preferences.FirstOrDefault(p => p.OriginKey == rule.Key);
            var existingFact = w.Facts.FirstOrDefault(f => f.OriginKey == rule.Key);
            var originRoot = OriginRoot(rule,sessions);

            // 1. Existing L4 item: auto-update in-place if unlocked & active and upstream changed
            if (existingPref != null)
            {
                if(existingPref.Locked)continue;
                if(existingPref.State==PreferenceState.Retired)
                {
                    if(existingPref.ReviewReason!="来源已移除" || !PreferenceService.Keep(w,existingPref))continue;
                    updatedL4++;
                }
                if (existingPref.IgnoreMissing) { existingPref.IgnoreMissing = false; updatedL4++; }

                if (existingPref.OriginHash != rule.Hash)
                {
                    existingPref.Title = rule.Title;
                    existingPref.Rule = rule.Text;
                    existingPref.Shared &= !rule.Text.Contains("[已隐藏]") && !rule.Text.Contains("[已脱敏]");
                    existingPref.OriginHash = rule.Hash;
                    existingPref.ReviewedHash = null;
                    existingPref.UpdatedAt = DateTimeOffset.Now;
                    if (existingPref.State == PreferenceState.ExitCandidate)
                    {
                        existingPref.State = PreferenceState.Active;
                        existingPref.ReviewReason = "";
                    }
                    updatedL4++;
                }
                else if (existingPref.State == PreferenceState.ExitCandidate && existingPref.ReviewReason == "来源已移除")
                {
                    PreferenceService.Keep(w, existingPref);
                    updatedL4++;
                }
                continue;
            }

            // 2. Existing L3 fact: auto-update in-place if upstream changed
            if (existingFact != null)
            {
                if(existingFact.CopyRoot==null && originRoot!=null)
                {
                    int index=w.Facts.IndexOf(existingFact);
                    existingFact=existingFact with {CopyRoot=originRoot};
                    w.Facts[index]=existingFact;
                    updatedL3++;
                }
                if (!existingFact.Locked && existingFact.Hash != rule.Hash)
                {
                    var idx = w.Facts.IndexOf(existingFact);
                    if (idx >= 0)
                    {
                        w.Facts[idx] = existingFact with
                        {
                            Hash = rule.Hash,
                            Title = rule.Title,
                            Text = rule.Text,
                            Shared = existingFact.Shared && !rule.Text.Contains("[已隐藏]") && !rule.Text.Contains("[已脱敏]"),
                            Path = rule.Copy
                        };
                        var owner = w.Directions.FirstOrDefault(d => d.Id == existingFact.DirectionId);
                        if (owner != null)
                        {
                            if (owner.CurrentCopy != null && owner.CurrentCopy == existingFact.Path && existingFact.Path != rule.Copy)
                                owner.CurrentCopy = null;
                            owner.Revision++;
                        }
                        updatedL3++;
                    }
                }
                continue;
            }

            // 3. Brand-new rule: auto-layer into L4 (global / user) vs L3 (project / reference / project feedback)
            bool routeToL4 = rule.Global;
            if (routeToL4)
            {
                var summary = rule.Text;
                // Avoid duplicating an identical manually written preference
                if (w.Preferences.Any(p => p.OriginKey==null && p.Rule==summary))
                    continue;

                bool defaultShared = !rule.Text.Contains("[已隐藏]") && !rule.Text.Contains("[已脱敏]");
                w.Preferences.Add(new UserPreference
                {
                    OriginKey = rule.Key,
                    OriginFile = rule.File,
                    OriginHash = rule.Hash,
                    Title = rule.Title,
                    Rule = summary,
                    Category = InferCategory(rule),
                    Source = rule.Source,
                    Shared = defaultShared,
                    Enabled = true,
                    State = PreferenceState.Active,
                    UpdatedAt = DateTimeOffset.Now
                });
                addedL4++;
            }
            else
            {
                var targetScene = Match(rule,w,sessions,out var root);
                if(targetScene==null && root!=null)
                {
                    targetScene=new Direction
                    {
                        Name=Path.GetFileName(root).Replace('_',' '), NativeRoot=root,
                        WorkspaceRoots=new(StringComparer.OrdinalIgnoreCase){root},
                        Progress=File.GetLastWriteTimeUtc(rule.File)
                    };
                    w.Directions.Add(targetScene);
                    createdScenes++;
                }
                if (targetScene == null) continue;
                var kind = rule.Type switch { "reference" => "路径参考", "project" => "项目状态", _ => "场景规范" };
                w.Facts.Add(new SceneFact(
                    rule.Key, rule.Hash, targetScene.Id, kind,
                    rule.Title, rule.Text,
                    rule.Source, rule.Copy, Shared: !rule.Text.Contains("[已隐藏]") && !rule.Text.Contains("[已脱敏]"), CopyRoot:originRoot??root));
                targetScene.Revision++;
                addedL3++;
            }
        }

        // Repair old native-only cards only where all observed roots agree.
        foreach(var d in w.Directions.Where(x=>x.LinkedTopicId==null && x.NativeRoot==null && x.WorkspaceRoots.Count==0))
        {
            var roots=w.Facts.Where(f=>f.DirectionId==d.Id).Select(f=>f.CopyRoot)
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(roots.Length!=1)continue;
            d.NativeRoot=roots[0];
            d.WorkspaceRoots.Add(roots[0]);
            updatedL3++;
        }
        // 4. Complete-scan removal detection (never flags on Cage Partial / Unavailable scans)
        foreach (var p in w.Preferences.Where(p => p.OriginKey != null && !p.IgnoreMissing && p.State == PreferenceState.Active))
        {
            if (scan.Missing(p) && !p.Locked && PreferenceService.Retire(w,p))
            {
                p.ReviewReason="来源已移除";
                exitFlagged++;
            }
        }

        foreach(var f in w.Facts.Where(f=>!f.Locked && scan.MissingKey(f.OriginKey)).ToArray())
        {
            w.RetiredFacts.Add(new(f,"来源已移除",DateTimeOffset.Now));
            w.Facts.Remove(f);
            var d=w.Directions.FirstOrDefault(d=>d.Id==f.DirectionId);
            if(d!=null){ if(d.CurrentCopy==f.Path)d.CurrentCopy=null; d.Revision++; }
            exitFlagged++;
        }
        var result = new AutoSyncResult(addedL4, updatedL4, addedL3, updatedL3, createdScenes, exitFlagged);
        if (result.AnyChange)
            w.Audit.Add($"{DateTime.Now:g} · 自动汇总记忆：L4 +{addedL4}/↻{updatedL4} · L3 +{addedL3}/↻{updatedL3}");
        return result;
    }

    internal static bool Apply(Workspace w, NativeRule rule, string? scene, bool shared)
    {
        if (Unchanged(w, rule)) return false;
        var existing = w.Preferences.FirstOrDefault(p => p.OriginKey == rule.Key);
        var fact = w.Facts.FirstOrDefault(f => f.OriginKey == rule.Key);
        if (scene != null)
        {
            var d = w.Directions.FirstOrDefault(d => d.Id == scene);
            if (d == null || existing != null) return false;
            if (fact != null)
            {
                if (fact.Locked || fact.DirectionId != scene) return false;
                w.Facts.Remove(fact);
                if (d.CurrentCopy == fact.Path && fact.Path != rule.Copy) d.CurrentCopy = null;
            }
            var kind = rule.Type switch { "reference" => "路径参考", "project" => "项目状态", _ => "场景规范" };
            w.Facts.Add(new(rule.Key, rule.Hash, d.Id, kind, rule.Title, rule.Text, rule.Source, rule.Copy, shared));
            d.Revision++;
            return true;
        }
        if (fact != null || existing is { Locked: true } or { State: PreferenceState.Retired } ||
           w.Preferences.Any(p => p != existing && (p.Title.Equals(rule.Title, StringComparison.OrdinalIgnoreCase) || p.Rule == rule.Text)))
            return false;
        var pref = existing ?? new UserPreference { OriginKey = rule.Key, OriginFile = rule.File };
        pref.Title = rule.Title;
        pref.Rule = rule.Text;
        pref.Category = InferCategory(rule);
        pref.Source = rule.Source;
        pref.Shared = shared;
        pref.ReviewedHash = null;
        pref.IgnoreMissing = false;
        pref.OriginHash = rule.Hash;
        pref.UpdatedAt = DateTimeOffset.Now;
        pref.State = PreferenceState.Active;
        pref.ReviewReason = "";
        if (existing == null) w.Preferences.Add(pref);
        return true;
    }
}
