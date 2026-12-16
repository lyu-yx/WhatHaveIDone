using System;
using System.Runtime.InteropServices;
namespace WhatHaveIDone;
internal static class DreamScheduler
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Size,Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input input);
    public static bool Idle()
    {
        var info=new Input {Size=(uint)Marshal.SizeOf<Input>()};
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount-info.Tick)>=900000;
    }
    public static bool Eligible(AppSettings s,Workspace w,DateTimeOffset now,bool idle)=>
        s.AutoEvolve && s.EnableAutoDream && s.BackgroundEstimatedTokenBudget>0 && idle &&
        w.LastDream.LocalDateTime.Date!=now.LocalDateTime.Date && now-w.LastDream>=TimeSpan.FromHours(6);
}
