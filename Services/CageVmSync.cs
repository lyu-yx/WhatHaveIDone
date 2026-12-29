using System.Threading;
using System.Threading.Tasks;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WhatHaveIDone;

internal sealed record CageSyncStatus(
    bool IsInstalled,
    bool IsVmRunning,
    int MirroredFileCount,
    string VmName,
    string Detail);

/// <summary>
/// Automatically discovers local Claude Cage Linux VMs (~/.claude-cage/state/lima/*) and mirrors
/// Claude Code transcripts from:
///   - /home/*/.claude/projects
///   - /home/*/.local/share/workbench/claude-accounts/*/config/projects (Cage v0.2.5+ relocated workbench)
///   - /home/*/.local/share/cage/claude-accounts/*/config/projects
/// Works in BOTH modes:
///   1) Live SSH incremental delta sync when Cage VM is running;
///   2) Zero-RAM offline qcow2+ext4 read-only disk inspection when Cage VM is stopped!
/// </summary>
internal static class CageVmSync
{
    private static readonly object SyncGate = new();
    private static DateTime _lastRemotePoll = DateTime.MinValue;
    private static readonly Dictionary<string, long> LastOfflineDiskTicks = new(StringComparer.OrdinalIgnoreCase);

    internal static string MirrorRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WhatHaveIDone",
        "cage_mirror");

    private sealed record CageVmEndpoint(
        string VmName,
        string VmDir,
        string DiskPath,
        string SshConfigPath,
        string HostAlias,
        string HostName,
        int Port);

    public static (List<string> MirrorRoots, CageSyncStatus Status) SyncAndGetMirrorRoots()
    {
        lock (SyncGate)
        {
            var vms = DiscoverCageVms();
            if (vms.Count == 0)
            {
                var cached = Directory.Exists(MirrorRoot) ? new List<string> { MirrorRoot } : new List<string>();
                int cachedFiles = CountLocalMirrorFiles();
                return (cached, new CageSyncStatus(false, false, cachedFiles, "", "未安装 Cage"));
            }

            bool shouldPoll = (DateTime.UtcNow - _lastRemotePoll).TotalSeconds >= 12;
            bool anyRunning = false;
            string primaryVmName = vms[0].VmName;

            if (shouldPoll)
            {
                _lastRemotePoll = DateTime.UtcNow;
                var sshExe = FindSshExecutable();

                foreach (var vm in vms)
                {
                    bool running = vm.Port > 0 && IsLocalPortListening(vm.HostName, vm.Port, timeoutMs: 150);
                    if (running && !string.IsNullOrWhiteSpace(sshExe))
                    {
                        anyRunning = true;
                        primaryVmName = vm.VmName;
                        MirrorVmTranscriptsViaSsh(sshExe, vm);
                    }
                    else if (File.Exists(vm.DiskPath))
                    {
                        // Offline zero-RAM qcow2+ext4 scan whenever disk timestamp changed (or never scanned yet)
                        TryMirrorOfflineQcow2Disk(vm);
                    }
                }
            }
            else
            {
                foreach (var vm in vms)
                {
                    if (vm.Port > 0 && IsLocalPortListening(vm.HostName, vm.Port, timeoutMs: 110))
                    {
                        anyRunning = true;
                        primaryVmName = vm.VmName;
                        break;
                    }
                }
            }

            int totalMirrored = CountLocalMirrorFiles();
            var detail = anyRunning
                ? $"Cage 在线 · {totalMirrored} 会话"
                : $"Cage 离线直读就绪 · {totalMirrored} 会话";

            var status = new CageSyncStatus(true, anyRunning, totalMirrored, primaryVmName, detail);
            var roots = Directory.Exists(MirrorRoot) ? new List<string> { MirrorRoot } : new List<string>();
            return (roots, status);
        }
    }

    public static IReadOnlyList<string> GetCageWatchDirectories()
    {
        var list = new List<string>();
        foreach (var profile in GetCageProfileDirs())
        {
            var limaDir = ResolveLimaStateDir(profile);
            if (!string.IsNullOrWhiteSpace(limaDir) && Directory.Exists(limaDir))
                list.Add(limaDir);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static List<CageVmEndpoint> DiscoverCageVms()
    {
        var endpoints = new List<CageVmEndpoint>();
        foreach (var profile in GetCageProfileDirs())
        {
            var limaDir = ResolveLimaStateDir(profile);
            if (string.IsNullOrWhiteSpace(limaDir) || !Directory.Exists(limaDir)) continue;

            try
            {
                foreach (var vmDir in Directory.EnumerateDirectories(limaDir))
                {
                    var name = Path.GetFileName(vmDir);
                    if (string.IsNullOrWhiteSpace(name)
                        || name.Equals("base", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("_", StringComparison.Ordinal))
                        continue;

                    var diskPath = Path.Combine(vmDir, "disk");
                    var sshCfg = Path.Combine(vmDir, "ssh.config");
                    if (!File.Exists(diskPath) && !File.Exists(sshCfg)) continue;

                    var (alias, host, port) = File.Exists(sshCfg) ? ParseSshConfig(sshCfg) : ("", "127.0.0.1", 0);
                    endpoints.Add(new CageVmEndpoint(name, vmDir, diskPath, sshCfg, alias, host, port));
                }
            }
            catch { }
        }
        return endpoints;
    }

    private static List<string> GetCageProfileDirs()
    {
        var list = new List<string>();
        if (Directory.Exists(UserOptions.Current.CageProfileDirectory))
            list.Add(UserOptions.Current.CageProfileDirectory);
        var envCfg = Environment.GetEnvironmentVariable("CLAUDE_CAGE_CONFIG");
        if (!string.IsNullOrWhiteSpace(envCfg))
        {
            var dir = Directory.Exists(envCfg) ? envCfg : Path.GetDirectoryName(envCfg);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) list.Add(dir);
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultProfile = Path.Combine(home, ".claude-cage");
        if (Directory.Exists(defaultProfile)) list.Add(defaultProfile);

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? ResolveLimaStateDir(string profileDir)
    {
        var directLima = Path.Combine(profileDir, "state", "lima");
        if (Directory.Exists(directLima)) return directLima;

        var storageJson = Path.Combine(profileDir, "environment-storage.json");
        if (File.Exists(storageJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(storageJson));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            var c1 = Path.Combine(val, "state", "lima");
                            if (Directory.Exists(c1)) return c1;
                            var c2 = Path.Combine(val, "lima");
                            if (Directory.Exists(c2)) return c2;
                        }
                    }
                }
            }
            catch { }
        }

        var cageDataDir = Environment.GetEnvironmentVariable("CAGE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(cageDataDir))
        {
            var fromData = Path.Combine(cageDataDir.Trim(), "state", "lima");
            if (Directory.Exists(fromData)) return fromData;
        }
        var cageHome = Environment.GetEnvironmentVariable("CAGE_HOME");
        if (!string.IsNullOrWhiteSpace(cageHome))
        {
            var fromHome = Path.Combine(cageHome.Trim(), "CageData", "state", "lima");
            if (Directory.Exists(fromHome)) return fromHome;
        }

        return null;
    }

    private static (string Alias, string Host, int Port) ParseSshConfig(string sshConfigPath)
    {
        string hostAlias = "";
        string hostName = "127.0.0.1";
        int port = 0;
        try
        {
            foreach (var raw in File.ReadLines(sshConfigPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                var key = parts[0];
                var val = parts[1].Trim().Trim('\'', '"');
                if (key.Equals("Host", StringComparison.OrdinalIgnoreCase) && !val.Contains('*'))
                    hostAlias = val;
                else if (key.Equals("Hostname", StringComparison.OrdinalIgnoreCase))
                    hostName = val;
                else if (key.Equals("Port", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out var p))
                    port = p;
            }
        }
        catch { }
        return (hostAlias, hostName, port);
    }

    private static bool IsLocalPortListening(string host, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient();
            var ar = client.BeginConnect(host, port, null, null);
            bool connected = ar.AsyncWaitHandle.WaitOne(timeoutMs);
            if (!connected) return false;
            client.EndConnect(ar);
            return true;
        }
        catch { return false; }
    }

    private static string? FindSshExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var seg in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cageExe = Path.Combine(seg.Trim(), "cage.exe");
                if (File.Exists(cageExe))
                {
                    var bundled = Path.Combine(seg.Trim(), "runtime", "openssh", "ssh.exe");
                    if (File.Exists(bundled)) return bundled;
                }
            }
            catch { }
        }

        var candidates = new List<string>();
        var cageHome = Environment.GetEnvironmentVariable("CAGE_HOME");
        if (!string.IsNullOrWhiteSpace(cageHome))
            candidates.Add(Path.Combine(cageHome.Trim(), "resources", "runtime", "openssh", "ssh.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cage", "resources", "runtime", "openssh", "ssh.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cage", "resources", "runtime", "openssh", "ssh.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe"));

        return candidates.FirstOrDefault(File.Exists);
    }

    // ==================== 1. LIVE SSH INCREMENTAL SYNC ====================

    private static void MirrorVmTranscriptsViaSsh(string sshExe, CageVmEndpoint vm)
    {
        if (string.IsNullOrWhiteSpace(vm.HostAlias)) return;

        // Scans /home/*/.claude/projects, /home/*/.local/share/workbench/claude-accounts/*/config/projects, and /home/*/.local/share/cage/...
        const string listCmd = "find /home -maxdepth 12 -type f \\( -path '*/projects/*.jsonl' -o -path '*/projects/*/memory/*.md' \\) ! -path '*/subagents/*' -printf '%T@\\t%s\\t%p\\n' 2>/dev/null | head -n 180";
        var listing = RunSshText(sshExe, vm, listCmd, timeoutMs: 3500);
        if (string.IsNullOrWhiteSpace(listing)) return;

        var vmMirrorDir = Path.Combine(MirrorRoot, SanitizeSegment(vm.VmName));
        Directory.CreateDirectory(vmMirrorDir);

        int syncedThisPass = 0;
        foreach (var rawLine in listing.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (syncedThisPass >= 30) break;
            var cols = rawLine.Trim().Split('\t');
            if (cols.Length < 3) continue;

            double.TryParse(cols[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mtimeUnix);
            if (!long.TryParse(cols[1], out var remoteSize) || remoteSize <= 0 || remoteSize > 60_000_000)
                continue;

            var remotePath = cols[2].Trim();
            bool markdown = IsMemoryFile(remotePath);
            if (markdown && remoteSize > 256000) continue;
            if (!markdown && !remotePath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;

            var localFile = BuildLocalMirrorPath(vmMirrorDir, remotePath);
            var fi = new FileInfo(localFile);
            long localSize = fi.Exists ? fi.Length : 0;
            if (localSize == remoteSize && (!markdown ||
                new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds() == (long)mtimeUnix)) continue;

            long startByteOneBased = (!markdown && localSize > 0 && remoteSize > localSize) ? localSize + 1 : 1;
            var escapedRemote = remotePath.Replace("'", "'\\''");
            var fetchCmd = startByteOneBased > 1
                ? $"tail -c +{startByteOneBased} '{escapedRemote}' 2>/dev/null"
                : $"cat '{escapedRemote}' 2>/dev/null";

            if (StreamSshToFile(sshExe, vm, fetchCmd, localFile, remoteSize, append: startByteOneBased > 1, timeoutMs: 5000))
            {
                ApplyMtime(localFile, (long)mtimeUnix);
                syncedThisPass++;
            }
        }
    }

    internal static void PushSharedMemory(string target)
    {
        var vm = DiscoverCageVms().SingleOrDefault(v => v.VmName == target);
        if (vm == null || vm.HostName != "127.0.0.1" || vm.Port <= 0 || string.IsNullOrEmpty(vm.HostAlias)
            || !IsLocalPortListening(vm.HostName, vm.Port, 200)) return;
        var ssh = FindSshExecutable();
        if (ssh == null) return;
        var doc = new MemoryStore(AutoMemory.Root).ReloadLatest();
        if (doc == null) return;
        string script = Convert.ToBase64String(Encoding.UTF8.GetBytes(AutoMemory.GuestScript));
        string command = $"python3 -c \"import base64;exec(base64.b64decode('{script}'))\"";
        using var result=new MemoryStream();
        var block=AutoMemory.CageSnapshot(doc.Work);
        if (!CopySshAsync(ssh,vm,command,result,8000,block).GetAwaiter().GetResult() || result.Length>2000000)
        {
            ClientReceipt.Log(AutoMemory.Root,"cage","传输失败");
            return;
        }
        var packet=JsonSerializer.Deserialize<PeerSnapshot>(result.ToArray());
        if(packet is not {Schema:1,Device:"Cage",Items.Length:<=200})return;
        var clean=packet with {Items=packet.Items.Where(MemoryExchange.Valid).Distinct().ToArray()};
        var path=Path.Combine(AutoMemory.Root,"MemoryV5","cage-inbox.json");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(clean));
        File.Move(tmp,path,true);
        ClientReceipt.Log(AutoMemory.Root,"cage","回传 "+clean.Items.Length+" 条",EvidenceIndex.Hash(block)[..20],true);
    }

    private static async Task<bool> CopySshAsync(string exe, CageVmEndpoint vm, string command, Stream output, int timeoutMs, string? input=null)
    {
        var start = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input!=null
        };
        foreach (string arg in new[] { "-F", vm.SshConfigPath, "-o", "UserKnownHostsFile=NUL",
            "-o", "ConnectTimeout=2", "-o", "BatchMode=yes", "--", vm.HostAlias, command })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start);
        if (process is null) return false;
        using var timeout = new CancellationTokenSource(timeoutMs);
        using var kill = timeout.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
        });
        try
        {
            async Task SendInput()
            {
                if (input == null) return;
                await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input),timeout.Token);
                process.StandardInput.Close();
            }
            await Task.WhenAll(SendInput(),
                process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return !timeout.IsCancellationRequested && process.ExitCode == 0;
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
    }

    private static string? RunSshText(string sshExe, CageVmEndpoint vm, string remoteCommand, int timeoutMs)
    {
        try
        {
            using var output = new MemoryStream();
            return CopySshAsync(sshExe, vm, remoteCommand, output, timeoutMs).GetAwaiter().GetResult()
                ? Encoding.UTF8.GetString(output.ToArray()) : null;
        }
        catch (Exception) { return null; }
    }

    private static bool StreamSshToFile(string sshExe, CageVmEndpoint vm, string remoteCommand,
        string localPath, long expectedSize, bool append, int timeoutMs)
    {
        string temp = localPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp))
            {
                if (append)
                {
                    using var existing = File.OpenRead(localPath);
                    existing.CopyTo(output);
                }
                if (!CopySshAsync(sshExe, vm, remoteCommand, output, timeoutMs).GetAwaiter().GetResult()
                    || output.Length < expectedSize || output.Length > 60_000_000) return false;
            }
            File.Move(temp, localPath, true);
            return true;
        }
        catch (Exception) { return false; }
        finally { try { File.Delete(temp); } catch (Exception) { } }
    }

    // ==================== 2. ZERO-RAM OFFLINE QCOW2 + EXT4 READER ====================

    private static void TryMirrorOfflineQcow2Disk(CageVmEndpoint vm)
    {
        try
        {
            var fi = new FileInfo(vm.DiskPath);
            if (!fi.Exists || fi.Length < 65536) return;

            long ticks = fi.LastWriteTimeUtc.Ticks;
            if (LastOfflineDiskTicks.TryGetValue(vm.DiskPath, out var prevTicks) && prevTicks == ticks)
                return;

            using var reader = Qcow2Ext4Inspector.TryOpen(vm.DiskPath);
            if (reader is null) return;

            var vmMirrorDir = Path.Combine(MirrorRoot, SanitizeSegment(vm.VmName));
            foreach (var entry in reader.FindClaudeTranscriptFiles())
            {
                if (entry.Size <= 0 || entry.Size > 40_000_000) continue;
                Directory.CreateDirectory(vmMirrorDir);
                var localFile = BuildLocalMirrorPath(vmMirrorDir, entry.FullPath);
                var localFi = new FileInfo(localFile);
                if (IsMemoryFile(entry.FullPath) && entry.Size > 256000) continue;
                if (localFi.Exists && localFi.Length == entry.Size && (!IsMemoryFile(entry.FullPath)
                    || new DateTimeOffset(localFi.LastWriteTimeUtc).ToUnixTimeSeconds()==entry.MtimeUnix)) continue;

                var data = reader.ReadFileBytes(entry.InodeNumber, (int)Math.Min(entry.Size, 40_000_000));
                if (data.Length > 0)
                {
                    var temp = localFile + ".tmp";
                    File.WriteAllBytes(temp, data);
                    File.Move(temp, localFile, true);
                    ApplyMtime(localFile, entry.MtimeUnix);
                }
            }

            LastOfflineDiskTicks[vm.DiskPath] = ticks;
        }
        catch { }
    }

    private static bool IsMemoryFile(string path) =>
        path.Contains("/memory/",StringComparison.Ordinal) &&
        path.EndsWith(".md",StringComparison.OrdinalIgnoreCase) &&
        !path.EndsWith("/MEMORY.md",StringComparison.OrdinalIgnoreCase);

    internal static string BuildLocalMirrorPath(string vmMirrorDir, string remotePath)
    {
        if (IsMemoryFile(remotePath))
        {
            var parent = Path.GetDirectoryName(Path.GetDirectoryName(remotePath))!;
            var folder = Path.Combine(vmMirrorDir,SanitizeSegment(Path.GetFileName(parent)), "memory");
            Directory.CreateDirectory(folder);
            var suffix = EvidenceIndex.Hash(remotePath)[..12];
            return Path.Combine(folder, SanitizeSegment(Path.GetFileNameWithoutExtension(remotePath)) + "-" + suffix + ".md");
        }
        var remoteProjectDir = Path.GetFileName(Path.GetDirectoryName(remotePath.Replace('/', '\\')) ?? "cage-project");
        var pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(remotePath)))[..8].ToLowerInvariant();
        var localProjectDir = Path.Combine(vmMirrorDir, SanitizeSegment(remoteProjectDir));
        Directory.CreateDirectory(localProjectDir);
        var remoteFileName = Path.GetFileNameWithoutExtension(remotePath);
        return Path.Combine(localProjectDir, $"{SanitizeSegment(remoteFileName)}-{pathHash}.jsonl");
    }

    private static void ApplyMtime(string localFile, long mtimeUnix)
    {
        if (mtimeUnix <= 1_000_000_000) return;
        try
        {
            File.SetLastWriteTimeUtc(localFile, DateTimeOffset.FromUnixTimeSeconds(mtimeUnix).UtcDateTime);
        }
        catch { }
    }

    private static int CountLocalMirrorFiles()
    {
        try
        {
            if (!Directory.Exists(MirrorRoot)) return 0;
            return Directory.EnumerateFiles(MirrorRoot, "*.jsonl", SearchOption.AllDirectories).Count();
        }
        catch { return 0; }
    }

    private static string SanitizeSegment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "cage";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        var s = sb.ToString().Trim();
        return s.Length <= 48 ? s : s[..48];
    }

    // ==================== LIGHTWEIGHT READ-ONLY QCOW2 + EXT4 PARSER ====================

    private sealed record Ext4FileHit(string FullPath, uint InodeNumber, long Size, long MtimeUnix);

    private sealed class Qcow2Ext4Inspector : IDisposable
    {
        private readonly FileStream _stream;
        private readonly Qcow2Ext4Inspector? _backing;
        private readonly int _clusterBits;
        private readonly int _clusterSize;
        private readonly ulong[] _l1Table;
        private readonly Dictionary<ulong, ulong[]> _l2Cache = new();
        private readonly Dictionary<long, byte[]> _clusterCache = new();

        private long _partOffset;
        private int _blockSize;
        private uint _inodesPerGroup;
        private int _inodeSize;
        private int _groupDescSize;
        private long _gdtOffset;

        private Qcow2Ext4Inspector(FileStream stream, Qcow2Ext4Inspector? backing, int clusterBits, ulong[] l1Table)
        {
            _stream = stream;
            _backing = backing;
            _clusterBits = clusterBits;
            _clusterSize = 1 << clusterBits;
            _l1Table = l1Table;
        }

        public static Qcow2Ext4Inspector? TryOpen(string qcow2Path, int depth = 0)
        {
            if (depth > 3 || !File.Exists(qcow2Path)) return null;
            FileStream? fs = null;
            try
            {
                fs = new FileStream(qcow2Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Span<byte> hdr = stackalloc byte[72];
                fs.ReadExactly(hdr);

                if (hdr[0] != (byte)'Q' || hdr[1] != (byte)'F' || hdr[2] != (byte)'I' || hdr[3] != 0xFB)
                {
                    fs.Dispose();
                    return null;
                }

                uint ver = BinaryPrimitives.ReadUInt32BigEndian(hdr[4..8]);
                if (ver is not (2 or 3)) { fs.Dispose(); return null; }

                ulong bfOff = BinaryPrimitives.ReadUInt64BigEndian(hdr[8..16]);
                uint bfSize = BinaryPrimitives.ReadUInt32BigEndian(hdr[16..20]);
                int cbits = (int)BinaryPrimitives.ReadUInt32BigEndian(hdr[20..24]);
                if (cbits is < 9 or > 21) { fs.Dispose(); return null; }

                uint l1Size = BinaryPrimitives.ReadUInt32BigEndian(hdr[36..40]);
                ulong l1Off = BinaryPrimitives.ReadUInt64BigEndian(hdr[40..48]);
                if (l1Size > 4_000_000) { fs.Dispose(); return null; }

                Qcow2Ext4Inspector? backing = null;
                if (bfOff > 0 && bfSize is > 0 and < 4096)
                {
                    var bfBytes = new byte[bfSize];
                    fs.Seek((long)bfOff, SeekOrigin.Begin);
                    fs.ReadExactly(bfBytes);
                    {
                        var bfPath = Encoding.UTF8.GetString(bfBytes);
                        if (!Path.IsPathRooted(bfPath))
                            bfPath = Path.Combine(Path.GetDirectoryName(qcow2Path) ?? "", bfPath);
                        backing = TryOpen(bfPath, depth + 1);
                    }
                }

                var l1Raw = new byte[l1Size * 8];
                fs.Seek((long)l1Off, SeekOrigin.Begin);
                try { fs.ReadExactly(l1Raw); }
                catch { backing?.Dispose(); throw; }

                var l1 = new ulong[l1Size];
                for (int i = 0; i < l1Size; i++)
                    l1[i] = BinaryPrimitives.ReadUInt64BigEndian(l1Raw.AsSpan(i * 8, 8));

                var inspector = new Qcow2Ext4Inspector(fs, backing, cbits, l1);
                if (depth == 0 && !inspector.InitializeExt4Partition())
                {
                    inspector.Dispose();
                    return null;
                }
                return inspector;
            }
            catch
            {
                fs?.Dispose();
                return null;
            }
        }

        private bool InitializeExt4Partition()
        {
            var gpt = ReadVirtual(512, 92);
            if (Encoding.ASCII.GetString(gpt, 0, 8) != "EFI PART") return false;

            ulong peLba = BinaryPrimitives.ReadUInt64LittleEndian(gpt.AsSpan(72, 8));
            uint numPe = Math.Min(16u, BinaryPrimitives.ReadUInt32LittleEndian(gpt.AsSpan(80, 4)));
            uint peSize = BinaryPrimitives.ReadUInt32LittleEndian(gpt.AsSpan(84, 4));
            if (peSize is < 128 or > 1024) return false;

            var entries = ReadVirtual((long)(peLba * 512), (int)(numPe * peSize));
            for (int i = 0; i < numPe; i++)
            {
                ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entries.AsSpan((int)(i * peSize + 32), 8));
                if (firstLba == 0) continue;

                long candidateOff = (long)(firstLba * 512);
                var sb = ReadVirtual(candidateOff + 1024, 512);
                ushort extMagic = BinaryPrimitives.ReadUInt16LittleEndian(sb.AsSpan(56, 2));
                if (extMagic != 0xEF53) continue;

                _partOffset = candidateOff;
                _inodesPerGroup = BinaryPrimitives.ReadUInt32LittleEndian(sb.AsSpan(40, 4));
                int logBlock = (int)BinaryPrimitives.ReadUInt32LittleEndian(sb.AsSpan(24, 4));
                if (logBlock is < 0 or > 6 || _inodesPerGroup == 0) return false;

                _blockSize = 1024 << logBlock;
                _inodeSize = BinaryPrimitives.ReadUInt16LittleEndian(sb.AsSpan(88, 2));
                if (_inodeSize < 128) _inodeSize = 128;
                uint incompat = BinaryPrimitives.ReadUInt32LittleEndian(sb.AsSpan(96, 4));
                _groupDescSize = (incompat & 0x80) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(sb.AsSpan(254, 2)) : 32;
                if (_groupDescSize < 32) _groupDescSize = 32;
                _gdtOffset = _partOffset + (_blockSize == 1024 ? 2048 : _blockSize);
                return true;
            }
            return false;
        }

        public List<Ext4FileHit> FindClaudeTranscriptFiles()
        {
            var hits = new List<Ext4FileHit>();
            foreach (var (rootName, rootIno, rootFt) in ListDir(2))
            {
                if (rootFt != 2 || rootName != "home") continue;
                foreach (var (user, userIno, userFt) in ListDir(rootIno))
                {
                    if (userFt != 2) continue;
                    // 1. /home/<user>/.claude/projects
                    TryWalkProjectsTree($"/home/{user}", userIno, [".claude", "projects"], hits);
                    // 2. /home/<user>/.local/share/workbench/claude-accounts/*/config/projects
                    WalkAccountsProjects($"/home/{user}", userIno, [".local", "share", "workbench", "claude-accounts"], hits);
                    // 3. /home/<user>/.local/share/cage/claude-accounts/*/config/projects
                    WalkAccountsProjects($"/home/{user}", userIno, [".local", "share", "cage", "claude-accounts"], hits);
                }
            }
            return hits;
        }

        private void WalkAccountsProjects(string basePath, uint startIno, string[] relSegments, List<Ext4FileHit> hits)
        {
            var accRoot = ResolvePathInode(startIno, relSegments);
            if (accRoot == 0) return;
            var accBasePath = basePath + "/" + string.Join("/", relSegments);
            foreach (var (accName, accIno, accFt) in ListDir(accRoot))
            {
                if (accFt != 2) continue;
                TryWalkProjectsTree($"{accBasePath}/{accName}", accIno, ["config", "projects"], hits);
                TryWalkProjectsTree($"{accBasePath}/{accName}", accIno, ["projects"], hits);
            }
        }

        private void TryWalkProjectsTree(string basePath, uint startIno, string[] relSegments, List<Ext4FileHit> hits)
        {
            var projIno = ResolvePathInode(startIno, relSegments);
            if (projIno == 0) return;
            WalkJsonlRecursive(projIno, basePath + "/" + string.Join("/", relSegments), depth: 0, hits);
        }

        private uint ResolvePathInode(uint currentIno, string[] segments)
        {
            uint ino = currentIno;
            foreach (var seg in segments)
            {
                var match = ListDir(ino).FirstOrDefault(e => e.Name == seg && e.FileType == 2);
                if (match.Inode == 0) return 0;
                ino = match.Inode;
            }
            return ino;
        }

        private static long InodeSize(byte[] inode)
        {
            long low = BinaryPrimitives.ReadUInt32LittleEndian(inode.AsSpan(4, 4));
            var mode = BinaryPrimitives.ReadUInt16LittleEndian(inode);
            if ((mode & 0xF000) != 0x8000) return low;
            long high = BinaryPrimitives.ReadUInt32LittleEndian(inode.AsSpan(108, 4));
            return (high << 32) | low;
        }

        private void WalkJsonlRecursive(uint dirIno, string prefix, int depth, List<Ext4FileHit> hits)
        {
            if (depth > 4 || hits.Count >= 160) return;
            foreach (var (name, ino, ft) in ListDir(dirIno))
            {
                if (name.Equals("subagents", StringComparison.OrdinalIgnoreCase)) continue;
                var full = $"{prefix}/{name}";
                if (ft == 2)
                {
                    WalkJsonlRecursive(ino, full, depth + 1, hits);
                }
                else if (name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || (ft==1 && IsMemoryFile(full)))
                {
                    var inodeBuf = ReadInode(ino);
                    long sz = InodeSize(inodeBuf);
                    long mtime = BinaryPrimitives.ReadUInt32LittleEndian(inodeBuf.AsSpan(16, 4));
                    hits.Add(new Ext4FileHit(full, ino, sz, mtime));
                }
            }
        }

        private List<(string Name, uint Inode, byte FileType)> ListDir(uint dirIno)
        {
            var res = new List<(string, uint, byte)>();
            var data = ReadFileBytes(dirIno, 2_000_000);
            int pos = 0;
            while (pos + 8 <= data.Length)
            {
                uint dIno = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
                ushort recLen = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 4, 2));
                byte nameLen = data[pos + 6];
                byte ftype = data[pos + 7];
                if (recLen < 8) break;
                if (dIno != 0 && nameLen > 0 && pos + 8 + nameLen <= data.Length)
                {
                    var name = Encoding.UTF8.GetString(data, pos + 8, nameLen);
                    if (name is not ("." or ".."))
                        res.Add((name, dIno, ftype));
                }
                pos += recLen;
            }
            return res;
        }

        private byte[] ReadInode(uint ino)
        {
            uint grp = (ino - 1) / _inodesPerGroup;
            uint idx = (ino - 1) % _inodesPerGroup;
            var gd = ReadVirtual(_gdtOffset + (long)grp * _groupDescSize, _groupDescSize);
            ulong itable = BinaryPrimitives.ReadUInt32LittleEndian(gd.AsSpan(8, 4));
            if (_groupDescSize >= 64)
                itable |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(gd.AsSpan(40, 4)) << 32;
            return ReadVirtual(_partOffset + (long)itable * _blockSize + (long)idx * _inodeSize, _inodeSize);
        }

        public byte[] ReadFileBytes(uint ino, int maxBytes)
        {
            var inode = ReadInode(ino);
            ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(inode.AsSpan(0, 2));
            int fsize = (int)Math.Min(InodeSize(inode), maxBytes);
            if (fsize <= 0) return Array.Empty<byte>();

            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(inode.AsSpan(32, 4));
            var iblock = inode.AsSpan(40, 60).ToArray();
            if ((flags & 0x10000000) != 0)
                return iblock[..Math.Min(60, fsize)];

            if ((flags & 0x80000) == 0)
                return Array.Empty<byte>();

            var extents = new List<(uint LogicalBlock, int Count, long PhysicalBlock)>();
            WalkExtents(iblock, extents);
            extents.Sort((a, b) => a.LogicalBlock.CompareTo(b.LogicalBlock));

            var output = new byte[fsize];
            int written = 0;
            uint curLogical = 0;

            foreach (var (lblk, nblk, pblk) in extents)
            {
                if (written >= fsize) break;
                if (lblk > curLogical)
                {
                    long gapBytes = (long)(lblk - curLogical) * _blockSize;
                    written += (int)Math.Min(fsize - written, gapBytes);
                    curLogical = lblk;
                }
                int take = (int)Math.Min(fsize - written, (long)nblk * _blockSize);
                if (pblk > 0 && take > 0)
                {
                    var chunk = ReadVirtual(_partOffset + pblk * _blockSize, take);
                    Buffer.BlockCopy(chunk, 0, output, written, chunk.Length);
                }
                written += take;
                curLogical += (uint)nblk;
            }

            return output;
        }

        private void WalkExtents(byte[] buf, List<(uint LogicalBlock, int Count, long PhysicalBlock)> acc)
        {
            if (buf.Length < 12) return;
            ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(0, 2));
            if (magic != 0xF30A) return;
            ushort entries = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(2, 2));
            ushort depth = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(6, 2));

            for (int i = 0; i < entries && 12 + (i + 1) * 12 <= buf.Length; i++)
            {
                var e = buf.AsSpan(12 + i * 12, 12);
                if (depth == 0)
                {
                    uint eeBlock = BinaryPrimitives.ReadUInt32LittleEndian(e[..4]);
                    ushort eeLen = BinaryPrimitives.ReadUInt16LittleEndian(e[4..6]);
                    ushort startHi = BinaryPrimitives.ReadUInt16LittleEndian(e[6..8]);
                    uint startLo = BinaryPrimitives.ReadUInt32LittleEndian(e[8..12]);
                    bool uninit = eeLen > 32768;
                    int actualLen = uninit ? eeLen - 32768 : eeLen;
                    long phys = uninit ? 0 : (((long)startHi << 32) | startLo);
                    acc.Add((eeBlock, actualLen, phys));
                }
                else
                {
                    uint leafLo = BinaryPrimitives.ReadUInt32LittleEndian(e[4..8]);
                    ushort leafHi = BinaryPrimitives.ReadUInt16LittleEndian(e[8..10]);
                    long leafBlk = ((long)leafHi << 32) | leafLo;
                    WalkExtents(ReadVirtual(_partOffset + leafBlk * _blockSize, _blockSize), acc);
                }
            }
        }

        private byte[] ReadVirtual(long voff, int length)
        {
            var res = new byte[length];
            int pos = 0;
            while (pos < length)
            {
                long cidx = voff / _clusterSize;
                int coff = (int)(voff % _clusterSize);
                int take = Math.Min(length - pos, _clusterSize - coff);
                var cluster = ReadCluster(cidx);
                Buffer.BlockCopy(cluster, coff, res, pos, take);
                voff += take;
                pos += take;
            }
            return res;
        }

        private byte[] ReadCluster(long cidx)
        {
            if (_clusterCache.TryGetValue(cidx, out var cached)) return cached;

            int l2Entries = _clusterSize / 8;
            long l1Idx = cidx / l2Entries;
            int l2Idx = (int)(cidx % l2Entries);

            if (l1Idx < 0 || l1Idx >= _l1Table.Length)
                return _backing is not null ? _backing.ReadCluster(cidx) : new byte[_clusterSize];

            ulong l2Off = _l1Table[l1Idx] & 0x00FF_FFFF_FFFF_FE00UL;
            if (l2Off == 0)
                return _backing is not null ? _backing.ReadCluster(cidx) : new byte[_clusterSize];

            if (!_l2Cache.TryGetValue(l2Off, out var l2))
            {
                var raw = new byte[_clusterSize];
                _stream.Seek((long)l2Off, SeekOrigin.Begin);
                _stream.ReadExactly(raw);
                l2 = new ulong[l2Entries];
                for (int i = 0; i < l2Entries; i++)
                    l2[i] = BinaryPrimitives.ReadUInt64BigEndian(raw.AsSpan(i * 8, 8));
                if (_l2Cache.Count > 64) _l2Cache.Clear();
                _l2Cache[l2Off] = l2;
            }

            ulong desc = l2[l2Idx];
            if (desc == 0)
                return _backing is not null ? _backing.ReadCluster(cidx) : new byte[_clusterSize];

            byte[] data;
            if ((desc & (1UL << 62)) != 0)
            {
                int x = 62 - (_clusterBits - 8);
                long compOff = (long)(desc & ((1UL << x) - 1));
                int sectors = (int)((desc >> x) & ((1UL << (_clusterBits - 8)) - 1)) + 1;
                var compBuf = new byte[sectors * 512];
                _stream.Seek(compOff, SeekOrigin.Begin);
                _stream.ReadExactly(compBuf);
                int read = compBuf.Length;
                data = new byte[_clusterSize];
                using var ms = new MemoryStream(compBuf, 0, read);
                using var deflate = new DeflateStream(ms, CompressionMode.Decompress);
                deflate.ReadExactly(data);
            }
            else if ((desc & 1UL) != 0)
            {
                data = new byte[_clusterSize];
            }
            else
            {
                long hostOff = (long)(desc & 0x00FF_FFFF_FFFF_FE00UL);
                if (hostOff == 0)
                    return _backing is not null ? _backing.ReadCluster(cidx) : new byte[_clusterSize];
                data = new byte[_clusterSize];
                _stream.Seek(hostOff, SeekOrigin.Begin);
                _stream.ReadExactly(data);
            }

            if (_clusterCache.Count > 160) _clusterCache.Clear();
            _clusterCache[cidx] = data;
            return data;
        }

        public void Dispose()
        {
            _backing?.Dispose();
            _stream.Dispose();
        }
    }
}
