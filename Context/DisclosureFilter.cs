using System.Text.RegularExpressions;
namespace WhatHaveIDone;
internal static class DisclosureFilter
{
    public static string Clean(string? value)
    {
        string text=GeminiClient.RedactSecrets(value??"");
        text=Regex.Replace(text,@"(?i)\b(bearer|password|token|api[_-]?key|secret)\s*[:= ]\s*\S+", "$1 [已隐藏]");
        return Regex.Replace(text,@"(?i)(?:[a-z]:[\\/]|/(?:home|users|mnt|root|var|tmp)/|\\\\)[^\r\n]*","[本地路径]");
    }
}
