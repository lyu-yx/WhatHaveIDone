using System.Text.RegularExpressions;
namespace WhatHaveIDone;
internal static class DisclosureFilter
{
    private static readonly Regex FileUriRx = new(@"(?i)file://[^\s""'<>()\[\]（）【】，。；：、！？]+", RegexOptions.Compiled);
    private static readonly Regex LocalPathRx = new(
        @"(?i)(?:(?<![A-Za-z0-9])[a-z]:[\\/]|/(?:home|users|mnt|root|var|tmp)/|\\\\)[^\s""'`<>()\[\]（）【】，。；：、！？]*(?:[ \t]+[^\s""'`<>()\[\]（）【】，。；：、！？]*[\\/][^\s""'`<>()\[\]（）【】，。；：、！？]*)*(?:[ \t]+[^\s""'`<>()\[\]（）【】，。；：、！？]+\.[A-Za-z0-9]{1,8})?",
        RegexOptions.Compiled);

    public static string Clean(string? value)
    {
        string text=GeminiClient.RedactSecrets(value??"");
        text=Regex.Replace(text,@"(?i)\b(bearer|password|token|api[_-]?key|secret)\s*[:= ]\s*\S+", "$1 [已隐藏]");
        text=FileUriRx.Replace(text,"[本地路径]");
        return LocalPathRx.Replace(text,"[本地路径]");
    }
}
