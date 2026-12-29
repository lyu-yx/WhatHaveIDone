using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal static class SessionReader
{
    private sealed class CachedFile
    {
        public long Length { get; set; }
        public long WriteTicks { get; set; }
        public List<Evidence> Batch = new();
        public long StartByte;
        public SessionMessage Capture(string path,string role,string text,DateTimeOffset when,string line)
        {
            var digest=EvidenceIndex.Hash(line);
            var id=EvidenceIndex.Hash(path+"|"+StartByte+"|"+digest);
            Batch.Add(new(id,StartByte,Encoding.UTF8.GetByteCount(line),digest,role,when,DisclosureFilter.Clean(text)));
            return new(role,text,when,id);
        }
        public long ByteOffset { get; set; }
        public string CustomTitle { get; set; } = "";
        public string Cwd { get; set; } = "";
        public string SessionUuid { get; set; } = "";
        public List<SessionMessage> AllRecentMessages { get; set; } = new();
        public int TotalMessageCount { get; set; }
        public int UserMessageCount { get; set; }
        public DateTimeOffset Start { get; set; } = DateTimeOffset.MinValue;
        public SessionRecord? Session { get; set; }
        public CachedFile Copy()
        {
            var copy = (CachedFile)MemberwiseClone();
            copy.Batch = new();
            copy.AllRecentMessages = new(AllRecentMessages);
            return copy;
        }
    }

    private sealed record CodexIndexEntry(string Id, string ThreadName, DateTimeOffset UpdatedAt);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, CachedFile> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BaselineFilters = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LastActiveFilters = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, CodexIndexEntry> _codexIndex = new(StringComparer.OrdinalIgnoreCase);
    private static long _codexIndexTicks;

    // Regexes compiled once for high speed (L0 zero-token denoising)
    private static readonly Regex SystemReminderRx = new(@"<system-reminder>[\s\S]*?</system-reminder>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AdditionalMetaRx = new(@"<ADDITIONAL_METADATA>[\s\S]*?</ADDITIONAL_METADATA>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UserSettingsRx = new(@"<USER_SETTINGS_CHANGE>[\s\S]*?</USER_SETTINGS_CHANGE>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ToolBlockRx = new(@"<(thought|thinking|tool_call|tool_result|function_calls|antml:[a-z0-9_:-]+)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WrapperTagsRx = new(@"</?(USER_REQUEST|command-message|command-name|local-command-caveat|local-command-stdout|codex_apps_client_time_context)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CodeFenceRx = new(@"```[\s\S]*?```", RegexOptions.Compiled);
    private static readonly Regex StackAndDiffLineRx = new(@"(?m)^\s*(at\s+[A-Za-z0-9_.`]+\(|Traceback \(most recent|File ""[^""]+"", line \d+|\+\s*CategoryInfo|\+\s*FullyQualifiedErrorId|@@\s*-\d+|\+\+\+\s+[ab]/|---\s+[ab]/).*$", RegexOptions.Compiled);
    private static readonly Regex LongUrlRx = new(@"https?://\S{65,}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SecretTokenRx = new(@"(?i)(AIza[0-9A-Za-z_\-]{20,}|sk-[A-Za-z0-9_\-]{16,}|gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})", RegexOptions.Compiled);
    private static readonly Regex SecretAssignRx = new(@"(?im)(x-goog-api-key|gemini[_-]?api[_-]?key|api[_-]?key|password|secret|access[_-]?token)\s*[:=]\s*[^\s,;""']+", RegexOptions.Compiled);
    private static readonly Regex MultiNewlineRx = new(@"\n{3,}", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRx = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TransitionalNarrationRx = new(@"^(好的[，,。!\s]*|没问题[，,。!\s]*|收到[，,。!\s]*)?(我先|让我先|现在我先|接下来我先|先来看看|先检查|先读取|正在读取|Let me |I'll first |I will first )", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<string> GetWatchableDirectories()
    {
        var dirs = new List<string>();
        dirs.AddRange(DiscoverClaudeRoots());
        dirs.AddRange(CageVmSync.GetCageWatchDirectories());
        var codex = DiscoverCodexRoots();
        dirs.AddRange(codex.SessionDirs);
        if (codex.RootExists && Directory.Exists(codex.PrimaryRoot))
            dirs.Add(codex.PrimaryRoot);
        dirs.AddRange(DiscoverAntigravityRoots());
        return dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [ThreadStatic] private static bool _history;
    [ThreadStatic] private static System.Threading.CancellationToken _stop;
    public static void Backfill(string[] enabled,System.Threading.CancellationToken token)
    {
        _history=true;
        _stop=token;
        try { Scan(enabled); } finally { _history=false; _stop=default; }
    }

    public static ScanResult Scan(IReadOnlyCollection<string>? enabledSources = null)
    {
        lock (Gate)
        {
            var enabledSet = enabledSources is null
                ? new HashSet<string>(["Claude Code", "Codex", "Antigravity"], StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(enabledSources, StringComparer.OrdinalIgnoreCase);

            var claudeRoots = DiscoverClaudeRoots();
            var codexRoots = DiscoverCodexRoots();
            var antigravityRoots = DiscoverAntigravityRoots();

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeRoots = new List<string>();
            var changes = new List<SessionDelta>();
            var filtersScanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isBaseline = false;

            // 1. Claude Code (Host Windows + Local Cage Linux VM)
            CageSyncStatus? cageStatus = null;
            if (enabledSet.Contains("Claude Code"))
            {
                var hasBaseline = BaselineFilters.Contains("Claude Code") && LastActiveFilters.Contains("Claude Code");
                if (!hasBaseline) isBaseline = true;
                filtersScanned.Add("Claude Code");

                var (cageMirrors, cStatus) = CageVmSync.SyncAndGetMirrorRoots();
                cageStatus = cStatus;

                foreach (var root in claudeRoots)
                {
                    activeRoots.Add(root);
                    ScanClaudeRoot(root, hasBaseline, seenPaths, changes, isCageMirror: false);
                }
                foreach (var cageRoot in cageMirrors)
                {
                    activeRoots.Add(cageRoot);
                    ScanClaudeRoot(cageRoot, hasBaseline, seenPaths, changes, isCageMirror: true);
                }
            }

            // 2. Codex (active JSONL + session_index.jsonl for compressed/archived threads)
            var indexOnlyCodexSessions = new List<SessionRecord>();
            if (enabledSet.Contains("Codex"))
            {
                var hasBaseline = BaselineFilters.Contains("Codex") && LastActiveFilters.Contains("Codex");
                if (!hasBaseline) isBaseline = true;
                filtersScanned.Add("Codex");
                RefreshCodexIndex(codexRoots.IndexFile);
                var coveredCodexIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in codexRoots.SessionDirs)
                {
                    activeRoots.Add(root);
                    ScanCodexRoot(root, hasBaseline, seenPaths, changes, coveredCodexIds);
                }
                indexOnlyCodexSessions = BuildCodexIndexSessions(codexRoots.IndexFile, coveredCodexIds);
            }

            // 3. Antigravity
            if (enabledSet.Contains("Antigravity"))
            {
                var hasBaseline = BaselineFilters.Contains("Antigravity") && LastActiveFilters.Contains("Antigravity");
                if (!hasBaseline) isBaseline = true;
                filtersScanned.Add("Antigravity");
                foreach (var root in antigravityRoots)
                {
                    activeRoots.Add(root);
                    ScanAntigravityRoot(root, hasBaseline, seenPaths, changes);
                }
            }

            // Remove deleted files from cache
            foreach (var stale in Cache.Keys
                .Where(p => activeRoots.Any(r => p.StartsWith(r.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            && !seenPaths.Contains(p))
                .ToArray())
            {
                Cache.Remove(stale);
            }

            foreach (var f in filtersScanned) BaselineFilters.Add(f);
            LastActiveFilters.Clear();
            foreach (var f in enabledSet) LastActiveFilters.Add(f);

            var allSessions = Cache.Values
                .Select(c => c.Session).OfType<SessionRecord>()
                .Where(s => enabledSet.Contains(s.Source) || (s.Source == "Claude · Cage" && enabledSet.Contains("Claude Code")))
                .Concat(indexOnlyCodexSessions)
                .OrderByDescending(s => s.LastActivity)
                .Take(600)
                .ToArray();

            var now = DateTimeOffset.Now;
            var statuses = new List<AgentConnectionStatus>
            {
                BuildAgentStatus("Claude Code", claudeRoots.Count > 0 || (cageStatus?.IsInstalled == true), enabledSet.Contains("Claude Code"), allSessions, now, claudeRoots.FirstOrDefault() ?? DefaultClaudePath(), cageStatus: cageStatus),
                BuildAgentStatus("Codex", codexRoots.RootExists, enabledSet.Contains("Codex"), allSessions, now, codexRoots.PrimaryRoot, codexRoots.ZstCount),
                BuildAgentStatus("Antigravity", antigravityRoots.Count > 0, enabledSet.Contains("Antigravity"), allSessions, now, antigravityRoots.FirstOrDefault() ?? DefaultAntigravityPath())
            };

            return new ScanResult(allSessions, changes, statuses, isBaseline);
        }
    }

    private static AgentConnectionStatus BuildAgentStatus(
        string name, bool detected, bool enabled, IReadOnlyList<SessionRecord> sessions, DateTimeOffset now, string path, int zstCount = 0, CageSyncStatus? cageStatus = null)
    {
        var matching = sessions.Where(s =>
            string.Equals(s.Source, name, StringComparison.OrdinalIgnoreCase)
            || (name == "Claude Code" && string.Equals(s.Source, "Claude · Cage", StringComparison.OrdinalIgnoreCase))).ToArray();
        var recent24 = matching.Count(s => (now - s.LastActivity).TotalHours <= 24);
        var fullParsed = matching.Count(s => !s.IsIndexOnly);
        string detail;
        if (!detected) detail = "未在本机检测到目录";
        else if (!enabled) detail = "已关闭监听";
        else if (name == "Claude Code" && cageStatus?.IsInstalled == true)
        {
            var cageCount = matching.Count(s => s.Source == "Claude · Cage");
            var hostCount = matching.Length - cageCount;
            detail = $"本机 {hostCount} 会话 · {cageStatus.Detail}";
        }
        else if (name == "Codex" && zstCount > 0) detail = $"已连接 · {fullParsed} 实时 / {matching.Length} 索引";
        else detail = $"已连接 · {matching.Length} 会话";
        return new AgentConnectionStatus(name, detected, enabled, matching.Length, recent24, path, detail);
    }

    private static string DefaultClaudePath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
    private static string DefaultCodexPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    private static string DefaultAntigravityPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "brain");

    private static List<string> DiscoverClaudeRoots()
    {
        var candidates = new List<string>();
        var envDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            candidates.Add(Path.Combine(envDir.Trim(), "projects"));
            candidates.Add(envDir.Trim());
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".claude", "projects"));
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData)) candidates.Add(Path.Combine(appData, "Claude", "projects"));
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData)) candidates.Add(Path.Combine(localAppData, "Claude", "projects"));
        return candidates.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed record CodexRoots(bool RootExists, string PrimaryRoot, List<string> SessionDirs, string? IndexFile, int ZstCount);

    private static CodexRoots DiscoverCodexRoots()
    {
        var candidates = new List<string>();
        var envDir = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(envDir)) candidates.Add(envDir.Trim());
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".codex"));
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData)) candidates.Add(Path.Combine(appData, "codex"));
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData)) candidates.Add(Path.Combine(localAppData, "codex"));

        var existingRoot = candidates.FirstOrDefault(Directory.Exists);
        if (existingRoot is null) return new CodexRoots(false, DefaultCodexPath(), new List<string>(), null, 0);

        var sessionDirs = new List<string>();
        var sessions = Path.Combine(existingRoot, "sessions");
        var archived = Path.Combine(existingRoot, "archived_sessions");
        if (Directory.Exists(sessions)) sessionDirs.Add(sessions);
        if (Directory.Exists(archived)) sessionDirs.Add(archived);

        var indexFile = Path.Combine(existingRoot, "session_index.jsonl");
        if (!File.Exists(indexFile)) indexFile = null;

        var zstCount = 0;
        try
        {
            if (Directory.Exists(sessions))
                zstCount = Directory.EnumerateFiles(sessions, "*.zst", SearchOption.AllDirectories).Count();
        }
        catch { }

        return new CodexRoots(true, existingRoot, sessionDirs, indexFile, zstCount);
    }

    private static List<string> DiscoverAntigravityRoots()
    {
        var candidates = new List<string>();
        var envDir = Environment.GetEnvironmentVariable("ANTIGRAVITY_HOME");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            candidates.Add(Path.Combine(envDir.Trim(), "brain"));
            candidates.Add(envDir.Trim());
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".gemini", "antigravity", "brain"));
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData)) candidates.Add(Path.Combine(appData, "antigravity", "brain"));
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData)) candidates.Add(Path.Combine(localAppData, "antigravity", "brain"));
        return candidates.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ==================== CLAUDE CODE PARSER ====================

    private static void ScanClaudeRoot(string root, bool hasBaseline, HashSet<string> seenPaths, List<SessionDelta> changes, bool isCageMirror = false)
    {
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(root)
                .EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                .Where(f => f.Length > 0 && !f.FullName.Contains("\\subagents\\", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(_history ? int.MaxValue : 200)
                .ToArray();
        }
        catch { return; }

        foreach (var file in files)
        {
            _stop.ThrowIfCancellationRequested();
            seenPaths.Add(file.FullName);
            if(_history && !Cache.ContainsKey(file.FullName) && EvidenceIndex.TryRestore(file)) continue;
            var writeTicks = file.LastWriteTimeUtc.Ticks;
            if (Cache.TryGetValue(file.FullName, out var prior) && prior.Length == file.Length && prior.WriteTicks == writeTicks)
            {
                if(_history) EvidenceIndex.Persist(file);
                continue;
            }

            try
            {
                var deltaMessages = ParseClaudeFileIncremental(file, prior, isCageMirror, out var updated);
                if (updated is null) continue;
                EvidenceIndex.Update(file.FullName,updated.Session,updated.Batch, prior?.Session!=null && file.Length>prior.Length && prior.ByteOffset>0);
                if(updated.Session!=null) updated.Batch=new();
                Cache[file.FullName] = updated;
                if(_history) EvidenceIndex.Persist(file);
                if (updated.Session is null) continue;
                EmitDelta(hasBaseline, prior?.Session is null, updated.Session, deltaMessages, changes);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Commit offsets in bytes. Never consume a partial UTF-8 character or an unfinished record.
    private static IEnumerable<string> ReadRecords(Stream stream, long length, CachedFile state)
    {
        const int maxBytes = 6_000_000;
        var buffer = new byte[65536];
        using var pending = new MemoryStream();
        long pos = state.ByteOffset;
        bool oversized = false;
        while (pos < length)
        {
            int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length - pos));
            if (count == 0) throw new EndOfStreamException();
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                int size = (end < 0 ? count : end) - start;
                oversized |= pending.Length + size > maxBytes;
                if (!oversized) pending.Write(buffer, start, size);
                if (end < 0) break;
                state.StartByte = state.ByteOffset;
                if (pending.Length>=3 && pending.GetBuffer()[0]==239 && pending.GetBuffer()[1]==187 && pending.GetBuffer()[2]==191) state.StartByte+=3;
                state.ByteOffset = pos + end + 1;
                if (!oversized)
                    yield return Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimStart('\uFEFF');
                pending.SetLength(0);
                oversized = false;
                start = end + 1;
            }
            pos += count;
        }
        // Some exporters omit the final newline. Only commit a complete JSON object.
        if (pending.Length > 0 && !oversized)
        {
            var tail = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimStart('\uFEFF');
            bool complete;
            try { using var doc = JsonDocument.Parse(tail); complete = doc.RootElement.ValueKind == JsonValueKind.Object; }
            catch (JsonException) { complete = false; }
            if (complete) { state.StartByte=pos-Encoding.UTF8.GetByteCount(tail); state.ByteOffset = pos; yield return tail; }
        }
    }

    private static List<SessionMessage> ParseClaudeFileIncremental(FileInfo file, CachedFile? prior, bool isCageMirror, out CachedFile? updated)
    {
        updated = null;
        var incremental = prior is not null && file.Length > prior.Length && prior.ByteOffset > 0;
        var state = incremental
            ? prior!.Copy()
            : new CachedFile { Start = DateTimeOffset.MaxValue };

        var added = new List<SessionMessage>();
        var fallbackTime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (incremental)
            stream.Seek(state.ByteOffset, SeekOrigin.Begin);

        foreach (var line in ReadRecords(stream, file.Length, state))
        {
            if (line.Length < 10) continue;

            // Fast pre-filter: skip huge snapshot/attachment/progress lines without JSON parsing
            var isTitle = line.Contains("\"custom-title\"", StringComparison.Ordinal) || line.Contains("\"agent-name\"", StringComparison.Ordinal);
            var isUserOrAssistant = line.Contains("\"type\":\"user\"", StringComparison.Ordinal)
                                    || line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)
                                    || line.Contains("\"type\": \"user\"", StringComparison.Ordinal)
                                    || line.Contains("\"type\": \"assistant\"", StringComparison.Ordinal);
            if (!isTitle && !isUserOrAssistant) continue;
            if (line.Length > 1_500_000) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                var type = GetString(root, "type");
                if (type is "custom-title")
                {
                    var ct = GetString(root, "customTitle");
                    if (!string.IsNullOrWhiteSpace(ct)) state.CustomTitle = ct.Trim();
                    continue;
                }
                if (type is "agent-name")
                {
                    var an = GetString(root, "agentName");
                    if (!string.IsNullOrWhiteSpace(an) && string.IsNullOrWhiteSpace(state.CustomTitle))
                        state.CustomTitle = an.Trim();
                    continue;
                }
                if (type is not ("user" or "assistant")) continue;
                if (root.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True) continue;
                if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) continue;

                var cwd = GetString(root, "cwd");
                if (!string.IsNullOrWhiteSpace(cwd)) state.Cwd = cwd;

                if (!root.TryGetProperty("message", out var msgObj) || msgObj.ValueKind != JsonValueKind.Object) continue;
                var role = GetString(msgObj, "role")?.ToLowerInvariant() ?? type;
                if (role is not ("user" or "assistant")) continue;

                var text = ExtractClaudeMessageText(msgObj);
                text = Clean(text);
                if (text.Length < 3) continue;

                var when = FindTime(root) ?? fallbackTime;
                if (state.Start == DateTimeOffset.MaxValue || when < state.Start) state.Start = when;
                var msg = state.Capture(file.FullName,role,text,when,line);
                AppendBounded(state.AllRecentMessages, msg);
                state.TotalMessageCount++;
                if (role == "user") state.UserMessageCount++;
                added.Add(msg);
            }
            catch (JsonException) { }
        }

        if (incremental && prior!.Session is null) state.Batch.InsertRange(0, prior.Batch);
        updated = state;
        state.Length = file.Length;
        state.WriteTicks = file.LastWriteTimeUtc.Ticks;

        if (state.AllRecentMessages.Count == 0 && string.IsNullOrWhiteSpace(state.CustomTitle))
            return added;

        var projectName = InferProjectName(state.Cwd, file.Directory?.Name ?? "");
        var title = !string.IsNullOrWhiteSpace(state.CustomTitle)
            ? TruncateTitle(state.CustomTitle)
            : BuildTitleFromMessages(state.AllRecentMessages, projectName);
        var lastActivity = state.AllRecentMessages.Count > 0 ? state.AllRecentMessages[^1].When : fallbackTime;
        var snippet = BuildRecentSnippet(state.AllRecentMessages);

        var rawUuid = ExtractClaudeRawUuid(file.Name, isCageMirror);
        var effectiveCwd = isCageMirror ? TranslateCagePathToWindowsIfPossible(state.Cwd) : state.Cwd;

        state.Session = new SessionRecord(
            Id: MakeStableId(isCageMirror ? "claude-cage" : "claude", file.FullName),
            RawSessionId: rawUuid,
            Source: isCageMirror ? "Claude · Cage" : "Claude Code",
            Title: title,
            ProjectName: projectName,
            WorkingDirectory: effectiveCwd,
            FilePath: file.FullName,
            Start: state.Start == DateTimeOffset.MaxValue ? fallbackTime : state.Start,
            LastActivity: lastActivity,
            MessageCount: state.TotalMessageCount,
            UserMessageCount: state.UserMessageCount,
            IsIndexOnly: false,
            RecentSnippet: snippet,
            Messages: state.AllRecentMessages.ToArray());

        return incremental ? added.TakeLast(12).ToList() : state.AllRecentMessages.TakeLast(8).ToList();
    }

    private static string ExtractClaudeMessageText(JsonElement msgObj)
    {
        if (!msgObj.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        var sb = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.String)
            {
                var s = block.GetString();
                if (!string.IsNullOrWhiteSpace(s)) sb.AppendLine(s);
                continue;
            }
            if (block.ValueKind != JsonValueKind.Object) continue;
            var btype = GetString(block, "type")?.ToLowerInvariant();
            if (btype is "tool_use" or "tool_result" or "thinking" or "image" or "document") continue;
            var t = GetString(block, "text");
            if (string.IsNullOrWhiteSpace(t)) continue;
            var trimmed = t.Trim();
            if (trimmed.StartsWith("<system-reminder>", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("</system-reminder>", StringComparison.OrdinalIgnoreCase))
                continue;
            sb.AppendLine(trimmed);
        }
        return sb.ToString();
    }

    // ==================== CODEX PARSER ====================

    private static void RefreshCodexIndex(string? indexFile)
    {
        if (string.IsNullOrWhiteSpace(indexFile) || !File.Exists(indexFile)) return;
        try
        {
            var info = new FileInfo(indexFile);
            if (info.LastWriteTimeUtc.Ticks == _codexIndexTicks && _codexIndex.Count > 0) return;
            var map = new Dictionary<string, CodexIndexEntry>(StringComparer.OrdinalIgnoreCase);
            using var stream = new FileStream(indexFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length < 10) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var id = GetString(root, "id");
                    var name = GetString(root, "thread_name");
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                    var updated = FindTime(root) ?? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                    if (!map.TryGetValue(id, out var existing) || updated >= existing.UpdatedAt)
                        map[id] = new CodexIndexEntry(id, name.Trim(), updated);
                }
                catch (JsonException) { }
            }
            _codexIndex = map;
            _codexIndexTicks = info.LastWriteTimeUtc.Ticks;
        }
        catch { }
    }

    private static void ScanCodexRoot(string root, bool hasBaseline, HashSet<string> seenPaths, List<SessionDelta> changes, HashSet<string> coveredCodexIds)
    {
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(root)
                .EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                .Where(f => f.Length > 0)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(_history ? int.MaxValue : 200)
                .ToArray();
        }
        catch { return; }

        foreach (var file in files)
        {
            _stop.ThrowIfCancellationRequested();
            seenPaths.Add(file.FullName);
            if(_history && !Cache.ContainsKey(file.FullName) && EvidenceIndex.TryRestore(file)) continue;
            var writeTicks = file.LastWriteTimeUtc.Ticks;
            if (Cache.TryGetValue(file.FullName, out var prior) && prior.Length == file.Length && prior.WriteTicks == writeTicks)
            {
                if(_history) EvidenceIndex.Persist(file);
                if (prior.Session != null && !string.IsNullOrWhiteSpace(prior.SessionUuid)) coveredCodexIds.Add(prior.SessionUuid);
                continue;
            }

            try
            {
                var deltaMessages = ParseCodexFileIncremental(file, prior, out var updated);
                if (updated is null) continue;
                EvidenceIndex.Update(file.FullName,updated.Session,updated.Batch, prior?.Session!=null && file.Length>prior.Length && prior.ByteOffset>0);
                if(updated.Session!=null) updated.Batch=new();
                Cache[file.FullName] = updated;
                if(_history) EvidenceIndex.Persist(file);
                if (updated.Session is null) continue;
                if (!string.IsNullOrWhiteSpace(updated.SessionUuid)) coveredCodexIds.Add(updated.SessionUuid);
                EmitDelta(hasBaseline, prior?.Session is null, updated.Session, deltaMessages, changes);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static List<SessionMessage> ParseCodexFileIncremental(FileInfo file, CachedFile? prior, out CachedFile? updated)
    {
        updated = null;
        var incremental = prior is not null && file.Length > prior.Length && prior.ByteOffset > 0;
        var state = incremental
            ? prior!.Copy()
            : new CachedFile { Start = DateTimeOffset.MaxValue };

        var added = new List<SessionMessage>();
        var fallbackTime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (incremental)
            stream.Seek(state.ByteOffset, SeekOrigin.Begin);

        foreach (var line in ReadRecords(stream, file.Length, state))
        {
            if (line.Length < 10) continue;
            var isMeta = line.Contains("\"session_meta\"", StringComparison.Ordinal);
            var isResponse = line.Contains("\"response_item\"", StringComparison.Ordinal);
            if (!isMeta && !isResponse) continue;
            if (line.Length > 1_500_000) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var type = GetString(root, "type");

                if (type == "session_meta" && root.TryGetProperty("payload", out var metaPayload) && metaPayload.ValueKind == JsonValueKind.Object)
                {
                    var sid = GetString(metaPayload, "id") ?? GetString(metaPayload, "session_id");
                    if (!string.IsNullOrWhiteSpace(sid)) state.SessionUuid = sid;
                    var cwd = GetString(metaPayload, "cwd");
                    if (!string.IsNullOrWhiteSpace(cwd)) state.Cwd = cwd;
                    continue;
                }

                if (type != "response_item") continue;
                if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
                if (!string.Equals(GetString(payload, "type"), "message", StringComparison.OrdinalIgnoreCase)) continue;

                var role = GetString(payload, "role")?.ToLowerInvariant();
                if (role is not ("user" or "assistant")) continue;

                if (role=="assistant" && GetString(payload,"phase")=="commentary") continue;
                var text = ExtractCodexMessageText(payload);
                if(role=="user")text=CoreMemory.UserText(text);
                text = Clean(text);
                if (text.Length < 3) continue;

                var when = FindTime(root) ?? fallbackTime;
                if (state.Start == DateTimeOffset.MaxValue || when < state.Start) state.Start = when;
                var msg = state.Capture(file.FullName,role,text,when,line);
                AppendBounded(state.AllRecentMessages, msg);
                state.TotalMessageCount++;
                if (role == "user") state.UserMessageCount++;
                added.Add(msg);
            }
            catch (JsonException) { }
        }

        if (incremental && prior!.Session is null) state.Batch.InsertRange(0, prior.Batch);
        updated = state;
        state.Length = file.Length;
        state.WriteTicks = file.LastWriteTimeUtc.Ticks;

        if (state.AllRecentMessages.Count == 0 || state.UserMessageCount == 0) return added;

        var projectName = InferProjectName(state.Cwd, "Codex");
        var indexTitle = !string.IsNullOrWhiteSpace(state.SessionUuid) && _codexIndex.TryGetValue(state.SessionUuid, out var idx)
            ? idx.ThreadName
            : "";
        var title = !string.IsNullOrWhiteSpace(indexTitle)
            ? TruncateTitle(indexTitle)
            : BuildTitleFromMessages(state.AllRecentMessages, projectName);

        if (IsCodexInternalReviewSession(title, state.AllRecentMessages))
        {
            state.Session = null;
            return new List<SessionMessage>();
        }

        var lastActivity = state.AllRecentMessages[^1].When;
        var snippet = BuildRecentSnippet(state.AllRecentMessages);

        state.Session = new SessionRecord(
            Id: MakeStableId("codex", string.IsNullOrWhiteSpace(state.SessionUuid) ? file.FullName : state.SessionUuid),
            RawSessionId: state.SessionUuid,
            Source: "Codex",
            Title: title,
            ProjectName: projectName,
            WorkingDirectory: state.Cwd,
            FilePath: file.FullName,
            Start: state.Start == DateTimeOffset.MaxValue ? fallbackTime : state.Start,
            LastActivity: lastActivity,
            MessageCount: state.TotalMessageCount,
            UserMessageCount: state.UserMessageCount,
            IsIndexOnly: false,
            RecentSnippet: snippet,
            Messages: state.AllRecentMessages.ToArray());

        return incremental ? added.TakeLast(12).ToList() : state.AllRecentMessages.TakeLast(8).ToList();
    }

    internal static bool IsCodexInternalReviewSession(string title, IReadOnlyList<SessionMessage> messages)
    {
        if (string.Equals(title.Trim(), "Guardian review", StringComparison.OrdinalIgnoreCase))
            return true;
        var firstUser = messages.FirstOrDefault(m => m.Role == "user")?.Text;
        if (string.IsNullOrWhiteSpace(firstUser)) return false;
        return firstUser.StartsWith("The following is the Codex agent history", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractCodexMessageText(JsonElement payload)
    {
        if (!payload.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";

        var sb = new StringBuilder();
        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var t = GetString(item, "text");
            if (!string.IsNullOrWhiteSpace(t)) sb.AppendLine(t.Trim());
        }
        return sb.ToString();
    }

    private static List<SessionRecord> BuildCodexIndexSessions(string? indexFile, HashSet<string> coveredCodexIds)
    {
        if (string.IsNullOrWhiteSpace(indexFile) || _codexIndex.Count == 0) return new List<SessionRecord>();
        var cutoff = DateTimeOffset.Now.AddDays(-90);
        return _codexIndex.Values
            .Where(e => !coveredCodexIds.Contains(e.Id) && e.UpdatedAt >= cutoff && e.ThreadName.Trim().Length >= 3)
            .OrderByDescending(e => e.UpdatedAt)
            .Take(180)
            .Select(e => new SessionRecord(
                Id: MakeStableId("codex-idx", e.Id),
                RawSessionId: e.Id,
                Source: "Codex",
                Title: TruncateTitle(e.ThreadName),
                ProjectName: "Codex 历史",
                WorkingDirectory: "",
                FilePath: indexFile,
                Start: e.UpdatedAt,
                LastActivity: e.UpdatedAt,
                MessageCount: 1,
                UserMessageCount: 1,
                IsIndexOnly: true,
                RecentSnippet: e.ThreadName,
                Messages: new[] { new SessionMessage("user", e.ThreadName, e.UpdatedAt) }))
            .ToList();
    }

    // ==================== ANTIGRAVITY PARSER ====================

    private static void ScanAntigravityRoot(string root, bool hasBaseline, HashSet<string> seenPaths, List<SessionDelta> changes)
    {
        var files = new List<FileInfo>();
        try
        {
            foreach (var convDir in new DirectoryInfo(root).EnumerateDirectories())
            {
                var transcriptPath = Path.Combine(convDir.FullName, ".system_generated", "logs", "transcript.jsonl");
                if (File.Exists(transcriptPath))
                {
                    var fi = new FileInfo(transcriptPath);
                    if (fi.Length > 0) files.Add(fi);
                }
            }
        }
        catch { return; }

        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(_history ? int.MaxValue : 200))
        {
            _stop.ThrowIfCancellationRequested();
            seenPaths.Add(file.FullName);
            if(_history && !Cache.ContainsKey(file.FullName) && EvidenceIndex.TryRestore(file)) continue;
            var writeTicks = file.LastWriteTimeUtc.Ticks;
            if (Cache.TryGetValue(file.FullName, out var prior) && prior.Length == file.Length && prior.WriteTicks == writeTicks)
            {
                if(_history) EvidenceIndex.Persist(file);
                continue;
            }

            try
            {
                var deltaMessages = ParseAntigravityFileIncremental(file, prior, out var updated);
                if (updated is null) continue;
                EvidenceIndex.Update(file.FullName,updated.Session,updated.Batch, prior?.Session!=null && file.Length>prior.Length && prior.ByteOffset>0);
                if(updated.Session!=null) updated.Batch=new();
                Cache[file.FullName] = updated;
                if(_history) EvidenceIndex.Persist(file);
                if (updated.Session is null) continue;
                EmitDelta(hasBaseline, prior?.Session is null, updated.Session, deltaMessages, changes);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static List<SessionMessage> ParseAntigravityFileIncremental(FileInfo file, CachedFile? prior, out CachedFile? updated)
    {
        updated = null;
        var incremental = prior is not null && file.Length > prior.Length && prior.ByteOffset > 0;
        var state = incremental
            ? prior!.Copy()
            : new CachedFile { Start = DateTimeOffset.MaxValue };

        var added = new List<SessionMessage>();
        var fallbackTime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (incremental)
            stream.Seek(state.ByteOffset, SeekOrigin.Begin);

        foreach (var line in ReadRecords(stream, file.Length, state))
        {
            if (line.Length < 10) continue;
            var isUser = line.Contains("\"USER_INPUT\"", StringComparison.Ordinal);
            var isModel = line.Contains("\"PLANNER_RESPONSE\"", StringComparison.Ordinal);
            if (!isUser && !isModel) continue;
            if (line.Length > 1_500_000) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var type = GetString(root, "type");

                string? role = null;
                string rawText = "";

                if (string.Equals(type, "USER_INPUT", StringComparison.OrdinalIgnoreCase))
                {
                    role = "user";
                    rawText = GetString(root, "content") ?? GetString(root, "text") ?? "";
                }
                else if (string.Equals(type, "PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase))
                {
                    var status = GetString(root, "status");
                    if (string.Equals(status, "ERROR", StringComparison.OrdinalIgnoreCase)) continue;
                    role = "assistant";
                    rawText = GetString(root, "response")
                              ?? GetString(root, "content")
                              ?? GetString(root, "text")
                              ?? "";
                }
                else continue;

                var text = Clean(rawText);
                if (text.Length < 3) continue;

                var when = FindTime(root) ?? fallbackTime;
                if (state.Start == DateTimeOffset.MaxValue || when < state.Start) state.Start = when;
                var msg = state.Capture(file.FullName,role,text,when,line);
                AppendBounded(state.AllRecentMessages, msg);
                state.TotalMessageCount++;
                if (role == "user") state.UserMessageCount++;
                added.Add(msg);
            }
            catch (JsonException) { }
        }

        if (incremental && prior!.Session is null) state.Batch.InsertRange(0, prior.Batch);
        updated = state;
        state.Length = file.Length;
        state.WriteTicks = file.LastWriteTimeUtc.Ticks;

        if (state.AllRecentMessages.Count == 0 || state.UserMessageCount == 0) return added;

        // Brain folder: <brain>/<conv-id>/.system_generated/logs/transcript.jsonl
        var convDir = file.Directory?.Parent?.Parent;
        var convId = convDir?.Name ?? file.Name;
        var taskTitle = TryReadAntigravityArtifactHeading(convDir?.FullName);
        var title = !string.IsNullOrWhiteSpace(taskTitle)
            ? TruncateTitle(taskTitle)
            : BuildTitleFromMessages(state.AllRecentMessages, "Antigravity");

        var lastActivity = state.AllRecentMessages[^1].When;
        var snippet = BuildRecentSnippet(state.AllRecentMessages);

        var inferredWorkspace = InferWorkspaceDirectoryFromText(state.AllRecentMessages);
        var projectName = !string.IsNullOrWhiteSpace(inferredWorkspace)
            ? InferProjectName(inferredWorkspace, "Antigravity")
            : InferProjectNameFromText(state.AllRecentMessages, "Antigravity");

        state.Session = new SessionRecord(
            Id: MakeStableId("antigravity", convId),
            RawSessionId: convId,
            Source: "Antigravity",
            Title: title,
            ProjectName: projectName,
            WorkingDirectory: !string.IsNullOrWhiteSpace(inferredWorkspace) ? inferredWorkspace : (convDir?.FullName ?? ""),
            FilePath: file.FullName,
            Start: state.Start == DateTimeOffset.MaxValue ? fallbackTime : state.Start,
            LastActivity: lastActivity,
            MessageCount: state.TotalMessageCount,
            UserMessageCount: state.UserMessageCount,
            IsIndexOnly: false,
            RecentSnippet: snippet,
            Messages: state.AllRecentMessages.ToArray());

        return incremental ? added.TakeLast(12).ToList() : state.AllRecentMessages.TakeLast(8).ToList();
    }

    private static string? TryReadAntigravityArtifactHeading(string? convDir)
    {
        if (string.IsNullOrWhiteSpace(convDir) || !Directory.Exists(convDir)) return null;
        foreach (var candidate in new[] { "task.md", "implementation_plan.md", "walkthrough.md" })
        {
            var path = Path.Combine(convDir, candidate);
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var line in File.ReadLines(path).Take(8))
                {
                    var t = line.Trim();
                    if (t.StartsWith('#'))
                    {
                        var heading = t.TrimStart('#', ' ').Trim();
                        if (heading.Length >= 4) return heading;
                    }
                }
            }
            catch { }
        }
        return null;
    }

    // ==================== SHARED HELPERS ====================

    private static void EmitDelta(bool hasBaseline, bool isNewSession, SessionRecord session, List<SessionMessage> deltaMessages, List<SessionDelta> changes)
    {
        if (!hasBaseline || deltaMessages.Count == 0) return;
        changes.Add(new SessionDelta(
            session.Id,
            session.Source,
            session.Title,
            session.ProjectName,
            session.FilePath,
            session.LastActivity,
            deltaMessages.TakeLast(12).ToArray(),
            isNewSession));
    }

    private static void AppendBounded(List<SessionMessage> list, SessionMessage msg)
    {
        // Consolidate consecutive intermediate assistant tool-narration messages within the same turn:
        // keeps the final/concluding assistant summary of each turn instead of 10+ "Let me read file X..." steps!
        if (msg.Role == "assistant" && list.Count > 0 && list[^1].Role == "assistant")
        {
            var prev = list[^1];
            bool prevIsTransitional = prev.Text.Length < 180 || TransitionalNarrationRx.IsMatch(prev.Text);
            bool sameTurnWindow = Math.Abs((msg.When - prev.When).TotalMinutes) <= 12;
            if (prevIsTransitional || (sameTurnWindow && msg.Text.Length >= prev.Text.Length * 0.7))
            {
                list[^1] = msg;
                return;
            }
        }

        // Keep first 2 user messages (original goal) + last 18 consolidated turn messages for low RAM usage
        list.Add(msg);
        if (list.Count > 24)
        {
            var headUsers = list.Where(m => m.Role == "user").Take(2).ToList();
            var tail = list.TakeLast(18).ToList();
            list.Clear();
            foreach (var h in headUsers)
                if (!tail.Contains(h)) list.Add(h);
            list.AddRange(tail);
        }
    }

    private static string BuildTitleFromMessages(IReadOnlyList<SessionMessage> messages, string fallback)
    {
        var firstUser = messages.FirstOrDefault(m => m.Role == "user")?.Text ?? messages.FirstOrDefault()?.Text ?? fallback;
        var firstLine = firstUser.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? fallback;
        return TruncateTitle(firstLine);
    }

    private static string BuildRecentSnippet(IReadOnlyList<SessionMessage> messages)
    {
        var latestUser = messages.LastOrDefault(m => m.Role == "user")?.Text
                         ?? messages.LastOrDefault()?.Text
                         ?? "";
        var clean = WhitespaceRx.Replace(latestUser, " ").Trim();
        return clean.Length <= 140 ? clean : clean[..139] + "…";
    }

    private static string TruncateTitle(string raw)
    {
        var clean = WhitespaceRx.Replace(raw ?? "", " ").Trim();
        if (clean.Length == 0) return "未命名会话";
        return clean.Length <= 58 ? clean : clean[..57] + "…";
    }

    private static string InferProjectName(string cwd, string dirFallback)
    {
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            var trimmed = cwd.TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("scratch-", StringComparison.OrdinalIgnoreCase))
                return name;
        }
        if (!string.IsNullOrWhiteSpace(dirFallback))
        {
            var clean = dirFallback.Trim('-');
            var parts = clean.Split("--", StringSplitOptions.RemoveEmptyEntries);
            var tail = parts.Length > 0 ? parts[^1] : clean;
            if (tail.Length > 28) tail = tail[..28];
            if (!string.IsNullOrWhiteSpace(tail)) return tail;
        }
        return "通用工作区";
    }

    private static string ExtractClaudeRawUuid(string fileName, bool isCageMirror)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (isCageMirror && stem.Length > 9 && stem[^9] == '-')
            return stem[..^9];
        return stem;
    }

    private static string TranslateCagePathToWindowsIfPossible(string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "";
        // Translate /c/Users/... or /mnt/d/... mapped paths inside Cage VM back to Windows host paths if they exist
        var m = Regex.Match(cwd.Trim(), @"^/(?:mnt/)?([a-zA-Z])/(.*)$");
        if (m.Success)
        {
            var winCandidate = $"{char.ToUpperInvariant(m.Groups[1].Value[0])}:\\{m.Groups[2].Value.Replace('/', '\\')}";
            if (Directory.Exists(winCandidate)) return winCandidate;
        }
        return cwd;
    }

    private static string InferWorkspaceDirectoryFromText(IReadOnlyList<SessionMessage> messages)
    {
        foreach (var msg in messages.Take(8))
        {
            foreach (Match match in Regex.Matches(msg.Text, @"file:///([A-Za-z]:/[^\s""'<>()\[\]]+)", RegexOptions.IgnoreCase))
            {
                var raw = Uri.UnescapeDataString(match.Groups[1].Value).Replace('/', '\\')
                    .TrimEnd('\\', ' ', '.', ',', '，', '。', ':', ';');
                var hashIdx = raw.IndexOf('#');
                if (hashIdx > 0) raw = raw[..hashIdx];
                if (raw.Contains("\\.gemini\\", StringComparison.OrdinalIgnoreCase)
                    || raw.Contains("\\AppData\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Directory.Exists(raw)) return raw;
                var parent = Path.GetDirectoryName(raw);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent)) return parent;
            }
            var matches = Regex.Matches(msg.Text, @"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n\t，。；：！？,;:!?\s]+(?: [A-Za-z0-9._\-]+)*\\?)+");
            foreach (Match match in matches)
            {
                var p = match.Value.TrimEnd('\\', '/', ' ', '.', ',', '，', '。', ':', ';');
                if (p.Contains("\\.gemini\\", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("\\AppData\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Directory.Exists(p)) return p;
                var parent = Path.GetDirectoryName(p);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent)) return parent;
            }
        }
        return "";
    }

    private static string InferProjectNameFromText(IReadOnlyList<SessionMessage> messages, string fallback)
    {
        var first = messages.FirstOrDefault(m => m.Role == "user")?.Text ?? "";
        var match = Regex.Match(first, @"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n\t，。；：！？,;:!?\s]+(?: [A-Za-z0-9._\-]+)*\\?)+");
        if (match.Success)
        {
            var p = match.Value.TrimEnd('\\', '/', ' ', '.', ',', '，', '。', ':', ';');
            var name = Path.GetFileName(p);
            if (!string.IsNullOrWhiteSpace(name) && (name.StartsWith('.') || Path.HasExtension(name)))
            {
                var parent = Path.GetDirectoryName(p);
                name = !string.IsNullOrWhiteSpace(parent) ? Path.GetFileName(parent) : "";
            }
            if (!string.IsNullOrWhiteSpace(name) && !IsNoisyFolderName(name)) return name;
        }
        return fallback;
    }

    internal static bool IsNoisyFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var n = name.Trim();
        return n.Equals("Desktop", StringComparison.OrdinalIgnoreCase)
               || n.Equals("Downloads", StringComparison.OrdinalIgnoreCase)
               || n.Equals("Documents", StringComparison.OrdinalIgnoreCase)
               || UserOptions.NoisyFolders.Contains(n, StringComparer.OrdinalIgnoreCase)
               || n.Equals("scratch", StringComparison.OrdinalIgnoreCase)
               || n.Equals("tmp", StringComparison.OrdinalIgnoreCase)
               || n.Equals("temp", StringComparison.OrdinalIgnoreCase)
               || n.Equals("Users", StringComparison.OrdinalIgnoreCase)
               || n.Equals("brain", StringComparison.OrdinalIgnoreCase)
               || n.StartsWith("scratch-", StringComparison.OrdinalIgnoreCase);
    }

    internal static readonly string[] AllCategories = ["日常工作", "前沿探索", "工程开发", "个人生活"];

    internal static string CycleCategory(string? current)
    {
        var idx = Array.IndexOf(AllCategories, current ?? "");
        return AllCategories[(idx + 1 + AllCategories.Length) % AllCategories.Length];
    }

    internal static string NormalizeCategory(string? raw, string title = "", string contextOrProject = "", string snippet = "")
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var r = raw.Trim();
            if (r.Contains("生活") || r.Contains("个人")) return "个人生活";
            if (r.Contains("日常") || r.Contains("工作") || r.Contains("求职") || r.Contains("学业")) return "日常工作";
            if (r.Contains("前沿") || r.Contains("探索") || r.Contains("量化") || r.Contains("研究") || r.Contains("科研")) return "前沿探索";
            if (r.Contains("工程") || r.Contains("开发")) return "工程开发";
        }
        return InferCategory(title, contextOrProject, snippet);
    }

    internal static string InferCategory(string? title, string? contextOrProject = "", string? snippet = "")
    {
        var text = $"{title} {contextOrProject} {snippet}".ToLowerInvariant();

        if (ContainsAnyKeyword(text,
                "签证", "visa", "护照", "领馆", "录指纹", "ds-160", "申根", "美签", "日签", "英签",
                "机票", "酒店", "出行", "旅行", "旅游", "行程", "租房", "搬家", "体检", "就医", "生活", "家庭", "证件"))
        {
            return "个人生活";
        }

        if (ContainsAnyKeyword(text,
                "面试", "八股", "简历", "求职", "春招", "秋招", "offer", "笔试", "刷题", "leetcode",
                "中期", "总结", "述职", "汇报", "周报", "月报", "答辩", "开题", "结题", "组会",
                "slides", "ppt", "课程", "作业", "考试", "实习", "教务", "报销", "通知", "申请表"))
        {
            return "日常工作";
        }

        if (ContainsAnyKeyword(text,
                "量化", "quant", "alpha", "因子", "回测", "sharpe", "icir", "策略", "k线", "选股", "期货", "行情",
                "论文", "paper", "arxiv", "文献", "综述", "sota", "benchmark", "微调", "finetune", "grpo", "rlhf",
                "前沿", "探索", "理论", "数学推导", "模型架构", "world model", "genie", "diffusion"))
        {
            return "前沿探索";
        }

        return "工程开发";
    }

    private static bool ContainsAnyKeyword(string haystack, params string[] keywords)
    {
        foreach (var kw in keywords)
            if (haystack.Contains(kw, StringComparison.Ordinal))
                return true;
        return false;
    }

    internal static string MakeStableId(string prefix, string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(prefix + ":" + key.ToLowerInvariant()));
        return prefix + "-" + Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }

    private static DateTimeOffset? FindTime(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "timestamp", "created_at", "updated_at", "time", "ts" })
        {
            if (!element.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), out var parsed)) return parsed;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            {
                try { return number > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(number) : DateTimeOffset.FromUnixTimeSeconds(number); } catch { }
            }
        }
        return null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        text = SystemReminderRx.Replace(text, "");
        text = AdditionalMetaRx.Replace(text, "");
        text = UserSettingsRx.Replace(text, "");
        text = ToolBlockRx.Replace(text, "");
        text = WrapperTagsRx.Replace(text, "");
        text = CodeFenceRx.Replace(text, " ");
        text = StackAndDiffLineRx.Replace(text, "");
        text = LongUrlRx.Replace(text, "[链接]");
        text = SecretTokenRx.Replace(text, "[已脱敏]");
        text = SecretAssignRx.Replace(text, "$1=[已脱敏]");
        text = MultiNewlineRx.Replace(text, "\n\n");
        return text.Trim();
    }
}
