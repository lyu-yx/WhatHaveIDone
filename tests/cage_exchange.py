"""Exercise the exact embedded guest script against an isolated fake home."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile

code = (Path(__file__).resolve().parents[1]/'Mcp/AutoMemory.cs').read_text(encoding='utf8').split('GuestScript = """')[1].split('"""')[0]
with tempfile.TemporaryDirectory() as tmp:
    home = Path(tmp).resolve()
    assert 'home = pathlib.Path.home().resolve()' in code
    code = code.replace('home = pathlib.Path.home().resolve()', 'home = pathlib.Path('+repr(str(home))+')')
    roots = [home/'.claude',home/'.local/share/cage/claude-accounts/a/config',home/'.local/share/workbench/claude-accounts/b/config']
    for folder in roots:
        folder.mkdir(parents=True)
        (folder/'CLAUDE.md').write_bytes(b'private instructions\n')
    payload = [dict(Title='test',Rule='prefer short answers')]
    (roots[1]/'whid-share.json').write_text(json.dumps(payload),encoding='utf8')
    for rule in ('v1','v2',''):
        text='<!-- WHATHAVEIDONE:L4-PREFERENCES:START -->\n'+rule+'\n<!-- WHATHAVEIDONE:L4-PREFERENCES:END -->' if rule else ''
        result=subprocess.run([sys.executable,'-c',code],input=text.encode(),capture_output=True,check=True)
        assert json.loads(result.stdout)==dict(Device='Cage',Schema=1,Items=payload)
        for folder in roots:
            data=(folder/'CLAUDE.md').read_text(encoding='utf8')
            assert data.strip()==('private instructions\n'+text).strip()
    print('PASS Cage explicit return queue and three configuration roots')
