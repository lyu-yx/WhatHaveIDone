"""Isolated end-to-end check using only the published programs and JSON over stdio."""
import json
import subprocess
import tempfile
from pathlib import Path

exe = Path(__file__).resolve().parents[1] / "release-memory-adapters" / "WhatHaveIDone.exe"


def invoke(data, *args):
    reply = subprocess.run([str(exe), *args, "--data-dir", str(root)],
                           input=json.dumps(data), capture_output=True,
                           encoding="utf8", timeout=20, check=True)
    return json.loads(reply.stdout)


def call(tool, **arguments):
    data = dict(jsonrpc="2.0", id=10, method="tools/call",
                params=dict(name=tool, arguments=arguments))
    result = invoke(data, "--mcp")["result"]
    assert not result["isError"], result
    return json.loads(result["content"][0]["text"])


def check(client, event, expected):
    event.update(cwd=str(root))
    data = invoke(event, "--memory-hook", client)
    if expected is None:
        assert data == {}, client
        return
    if client == "antigravity":
        text = data["injectSteps"][0]["systemMessage"]["systemMessage"]
    elif client == "cursor":
        text = data["additional_context"]
    else:
        text = data["hookSpecificOutput"]["additionalContext"]
    assert json.loads(text.split("\n", 1)[1]) == expected, client


with tempfile.TemporaryDirectory() as temp:
    root = Path(temp).resolve()
    clients = {
        "copilot": dict(session_id="s", hook_event_name="UserPromptSubmit"),
        "codex": dict(session_id="s", hook_event_name="UserPromptSubmit"),
        "claude": dict(session_id="s", hook_event_name="UserPromptSubmit"),
        "gemini": dict(session_id="s", hook_event_name="BeforeAgent"),
        "cursor": dict(session_id="s", hook_event_name="sessionStart", workspace_roots=[str(root)]),
        "antigravity": dict(conversationId="s", hookEventName="PreInvocation")
    }
    revision, since = "new", None
    for mode in ("snapshot", "delta"):
        write = call("upsert_user_preference", title="adapter test", rule="use "+mode,
                     expectedRevision=revision)
        revision = write["revision"]
        current = call("get_memory_changes", sessionId="poll", cwd=str(root), since=since)
        since = current["version"]
        assert current["mode"] == mode and len(current["upsert"]) == 1
        for client, event in clients.items():
            check(client, event, current)
            if client == "cursor":
                event.update(hook_event_name="postToolUse", conversation_id=event.pop("session_id","s"))
            check(client, event, None)
        for client in clients:
            log=json.loads((root/'MemoryV5'/'receipts'/(client+'.json')).read_bytes())
            assert log['Version']==since and log['Delivered'] and log['Status']=="无变化"
        print("PASS", mode, "and unchanged for six hook clients vs. MCP with receipt verification")
