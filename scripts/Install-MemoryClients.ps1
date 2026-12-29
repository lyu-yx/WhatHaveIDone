#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('copilot','windsurf','opencode')][string]$Client,
    [ValidateSet('Check','Install','Remove')][string]$Mode='Check',
    [string]$Program,
    [string]$ProfileRoot=$HOME
)
$ErrorActionPreference='Stop'
if (!$Program) {
    $root = Split-Path -Parent $PSScriptRoot
    $Program = Join-Path $root 'bin/Release/net10.0-windows/WhatHaveIDone.exe'
    foreach ($dir in @($PSScriptRoot, $root, (Join-Path $root 'release'))) {
        $candidate = Join-Path $dir 'WhatHaveIDone.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $Program = $candidate; break }
    }
}
$program = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Program)
if($Mode -eq 'Install' -and !(Test-Path -LiteralPath $program -PathType Leaf)){throw 'Missing WhatHaveIDone.exe'}
$path=Join-Path $ProfileRoot (@{
    copilot='AppData/Roaming/Code/User/mcp.json'
    windsurf='.codeium/windsurf/mcp_config.json'
    opencode='.config/opencode/opencode.json'
}[$Client])
$key=@{copilot='servers';windsurf='mcpServers';opencode='mcp'}[$Client]
$entry=@{command=$program;args=@('--mcp')}
if($Client -eq 'copilot'){$entry['type']='stdio'}
if($Client -eq 'opencode'){$entry=@{type='local';command=@($program,'--mcp');enabled=$true}}
$raw=if(Test-Path -LiteralPath $path){[IO.File]::ReadAllText($path)}else{$null}
if($Client -eq 'opencode' -and (Test-Path -LiteralPath ($path+'c'))){throw 'Existing opencode.jsonc detected. Merge manually to keep comments.'}
if($null -ne $raw -and $raw -match '(?m)^\s*//|/\*'){throw 'JSONC detected. Merge manually to keep comments.'}
$cfg=if($null -eq $raw){@{}}else{ConvertFrom-Json -InputObject $raw -AsHashtable -Depth 100}
if($cfg -isnot [Collections.IDictionary]){throw 'Invalid config'}
if(!$cfg.Contains($key)){$cfg[$key]=@{}}
$servers=$cfg[$key]
if($servers -isnot [Collections.IDictionary]){throw 'Invalid server group'}
$installed=$servers.Contains('whathaveidone')
if($Mode -eq 'Check'){return [pscustomobject]@{Config=$path;Present=$installed;Program=$program}}
if($installed){
    $old=$servers['whathaveidone']
    if($old.Count -ne $entry.Count){throw 'Preserving customized registration'}
    foreach($name in $entry.Keys){
        if((ConvertTo-Json -InputObject $entry[$name] -Compress) -cne (ConvertTo-Json -InputObject $old[$name] -Compress)){throw 'Conflicting registration preserved'}
    }
}
if($Mode -eq 'Remove'){
    if(!$installed){return}
    $servers.Remove('whathaveidone')
}else{
    if($installed){return}
    $servers['whathaveidone']=$entry
}
New-Item -ItemType Directory -Path (Split-Path $path) -Force|Out-Null
$tmp="$path.$([guid]::NewGuid()).tmp"
[IO.File]::WriteAllText($tmp,($cfg|ConvertTo-Json -Depth 100),[Text.UTF8Encoding]::new($false))
if($null -eq $raw){[IO.File]::Move($tmp,$path)}
else{
    if([IO.File]::ReadAllText($path) -cne $raw){throw 'Configuration changed during update'}
    [IO.File]::Replace($tmp,$path,"$path.whid.bak")
}
Write-Output "$Mode $path"
