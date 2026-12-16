using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
namespace WhatHaveIDone;
internal static class PersonalMemory
{
    // Local notes are visible in Core only, never added to the sync or Dreaming input.
    internal static List<MemoryCard> Load(string? root,Workspace work)
    {
        var result=new List<MemoryCard>();
        if(root==null)return result;
        var folder=Path.Combine(root,"Personal");
        if(!Directory.Exists(folder))return result;
        try
        {
            foreach(var path in Directory.EnumerateFiles(folder,"*.json").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                if(new FileInfo(path).Length>256000)continue;
                Digest[] cards;
                try {cards=JsonSerializer.Deserialize<Digest[]>(File.ReadAllBytes(path))??[];}
                catch(JsonException){continue;}
                foreach(var card in cards)
                {
                    if(card==null||string.IsNullOrWhiteSpace(card.Title)||string.IsNullOrWhiteSpace(card.Conclusion))continue;
                    var id="personal-"+EvidenceIndex.Hash(Path.GetFileName(path)+"/"+card.Title);
                    var row=new Instruction(id,"local","本人","personal",File.GetLastWriteTime(path),
                        "个人记录",card.Title,card.Conclusion,"手动记录",[],null);
                    result.Add(new(row,null,work.Curated.GetValueOrDefault(id)??(card with {Origin="我的记忆",Basis=card.Basis??""})));
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        return result;
    }
}
