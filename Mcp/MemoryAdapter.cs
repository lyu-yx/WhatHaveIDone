using System;
using System.Text.Json.Nodes;

namespace WhatHaveIDone;

// Decode only routing metadata. The prompt and tool results never enter the memory store.
internal abstract class MemoryAdapter(string id)
{
    public string Id => id;
    public abstract MemoryRequest? Decode(JsonObject input);
    public abstract object Encode(string context);

    protected MemoryRequest? Route(string? session,string? path,string? native=null,string? agent=null)
    {
        var cwd=ProjectScope.DirectoryKey(path);
        if(cwd==null || string.IsNullOrWhiteSpace(session))return null;
        return new(Id,session,cwd,string.IsNullOrWhiteSpace(native)?null:SessionReader.MakeStableId(Id,native),agent);
    }

    private sealed class Prompt(string client,string evt) : MemoryAdapter(client)
    {
        public override MemoryRequest? Decode(JsonObject input)
        {
            if(input["hook_event_name"]?.ToString()!=evt)return null;
            var session=input["session_id"]?.GetValue<string>();
            var native=Id switch
            {
                "claude"=>input["transcript_path"]?.GetValue<string>(),
                "codex"=>session,
                _=>null
            };
            return Route(session,input["cwd"]?.GetValue<string>(),native,input["agent_id"]?.ToString());
        }
        public override object Encode(string context) =>
            new {hookSpecificOutput=new {hookEventName=evt,additionalContext=context}};
    }

    private sealed class Antigravity() : MemoryAdapter("antigravity")
    {
        public override MemoryRequest? Decode(JsonObject input)
        {
            if(input["hookEventName"]?.ToString()!="PreInvocation")return null;
            var session=input["conversationId"]?.GetValue<string>();
            return Route(session,input["cwd"]?.GetValue<string>(),session);
        }
        public override object Encode(string context) =>
            new {injectSteps=new[]{new {systemMessage=new {systemMessage=context}}}};
    }

    private sealed class Cursor() : MemoryAdapter("cursor")
    {
        public override MemoryRequest? Decode(JsonObject input)
        {
            if(input["hook_event_name"]?.ToString() is not ("sessionStart" or "postToolUse"))return null;
            if(input["workspace_roots"] is not JsonArray {Count:1} roots)return null;
            return Route((input["session_id"]??input["conversation_id"])?.GetValue<string>(),roots[0]?.GetValue<string>());
        }
        public override object Encode(string context) => new {additional_context=context};
    }

    private static readonly MemoryAdapter[] All=[
        new Prompt("copilot","UserPromptSubmit"), new Prompt("codex","UserPromptSubmit"), new Prompt("claude","UserPromptSubmit"),
        new Antigravity(), new Prompt("gemini","BeforeAgent"), new Cursor()
    ];
    internal static MemoryAdapter? Find(string id)=>Array.Find(All,a=>a.Id==id);
}
