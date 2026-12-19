using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace WhatHaveIDone;

internal static class CrashLog
{
    internal const int Limit = 2 * 1024 * 1024;
    private static string? last;
    private static int repeats;
    private static DateTime since;

    internal static void Rotate(string path) => Write(path, null);

    internal static void Write(string path, Exception? error)
    {
        try
        {
            using var mutex = new Mutex(false, @"Local\WhatHaveIDone.CrashLog");
            try { if (!mutex.WaitOne(500)) return; }
            catch (AbandonedMutexException) { }
            try
            {
                Roll(path, 0);
                if (error is AggregateException aggregate)
                    foreach (var inner in aggregate.Flatten().InnerExceptions) Append(path, inner);
                else if (error != null) Append(path, error);
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception) { /* Logging must never mask the original failure. */ }
    }

    private static void Roll(string path, int extra)
    {
        if (!File.Exists(path) || new FileInfo(path).Length + extra < Limit) return;
        if (File.Exists(path+".1")) File.Move(path+".1",path+".2",true);
        File.Move(path,path+".1",true);
    }

    private static void Append(string path, Exception error)
    {
        string message = GeminiClient.RedactSecrets(error.ToString());
        if (error is SocketException { SocketErrorCode: SocketError.OperationAborted })
        {
            var key = path + message;
            var now = DateTime.UtcNow;
            if (last == key && File.Exists(path))
            {
                repeats++;
                if (now - since < TimeSpan.FromMinutes(5) && (repeats & (repeats-1)) != 0) return;
                message = $"Socket 995 · 同一调用栈累计重复 {repeats} 次";
            }
            else repeats = 0;
            last = key;
            since = now;
        }
        if (message.Length > 128000) message = message[..128000] + "…";
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n\n";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Roll(path, Encoding.UTF8.GetByteCount(line));
        File.AppendAllText(path,line,new UTF8Encoding(false));
    }
}
