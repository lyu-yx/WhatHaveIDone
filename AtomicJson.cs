using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;

namespace WhatHaveIDone;

internal static class UserOptions
{
    public static AppSettings Current { get; set; } = new();
    public static string[] NoisyFolders => Current.NoisyFolders ?? [];
}

// The application owns its named instance mutex for the entire read/modify/write cycle.
internal static class AtomicJson
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private static readonly HashSet<string> Damaged = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase);
    public static string? Warning { get; private set; }
    public static event Action<string>? Notice;

    private static void Report(string path, string message, Exception error)
    {
        Warning = $"{Path.GetFileName(path)} {message}";
        try { File.AppendAllText(path + ".log", $"{DateTimeOffset.Now:o} {Warning} {error.GetType().Name} {error.HResult}\n"); }
        catch (Exception) { }
        Notice?.Invoke(Warning);
    }

    public static T? Load<T>(string path) where T : class
    {
        foreach (var source in new[] { path, path + ".bak" })
        {
            try
            {
                var result = JsonSerializer.Deserialize<T>(File.ReadAllText(source), Options) ?? throw new JsonException();
                if (source != path) Report(path, "已从备份恢复", new InvalidDataException());
                return result;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (JsonException e)
            {
                if (source == path) Damaged.Add(path);
                Report(source, "格式异常，原文件将保留", e);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Blocked.Add(path);
                Report(path, "读取失败，已暂停写入，请检查权限并重启", e);
            }
        }
        return null;
    }

    public static bool Save<T>(string path, T value)
    {
        if (Blocked.Contains(path)) return false;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(true);
            }
            if (File.Exists(path))
            {
                string backup = Damaged.Contains(path) ? path + ".corrupt-" + Guid.NewGuid().ToString("N") : path + ".bak";
                File.Replace(temp, path, backup);
            }
            else File.Move(temp, path);
            Damaged.Remove(path);
            return true;
        }
        catch (Exception e)
        {
            Report(path, "保存失败，请检查磁盘空间和权限", e);
            return false;
        }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
