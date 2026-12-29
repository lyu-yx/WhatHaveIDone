#Requires -Version 7.0
param(
    [string]$Build,
    [ValidateSet('codex','claude','antigravity','gemini','cursor')]
    [string[]]$Clients = @('codex','claude','antigravity'),
    [ValidateSet('Install','Check','Remove')][string]$Mode='Install',
    [string]$ProfileRoot=$HOME
)
$ErrorActionPreference='Stop'
if (!$Build) {
    $root = Split-Path -Parent $PSScriptRoot
    $Build = Join-Path $root 'bin/Release/net10.0-windows'
    foreach ($dir in @($root, (Join-Path $root 'release'))) {
        if (Test-Path -LiteralPath (Join-Path $dir 'WhatHaveIDone.exe') -PathType Leaf) { $Build = $dir; break }
    }
}
$dest=Join-Path $ProfileRoot 'AppData/Local/WhatHaveIDone/PromptHook'
$exe=Join-Path $dest 'WhidMemoryHook.exe'
$command=$exe.Replace('\','/')
if($command -notmatch '^[a-zA-Z]:/[a-zA-Z0-9_./-]+$'){throw 'Hook installation requires a shell-safe profile path without spaces'}
$targets=@{
    codex=@('.codex/hooks.json','UserPromptSubmit')
    claude=@('.claude/settings.json','UserPromptSubmit')
    antigravity=@('.gemini/config/hooks.json','PreInvocation')
    gemini=@('.gemini/settings.json','BeforeAgent')
    cursor=@('.cursor/hooks.json','sessionStart','postToolUse')
}

function Update-WhidHandlers($Entries,$Line,$Handler,$Nested) {
    $found=$false
    foreach($entry in $Entries){
        if($Nested -and $entry.hooks -isnot [array]){throw 'Invalid hook handler group'}
        $list=if($Nested){$entry.hooks}else{$entry}
        $kept=@()
        $removed=$false
        foreach($h in $list){
            if($h.command -eq $Line){
                $found=$true
                if($Mode -eq 'Remove'){$removed=$true;continue}
            } elseif($h.command -like '*WhidMemoryHook.exe --memory-hook *'){
                throw 'Conflicting WhatHaveIDone hook, existing command preserved'
            }
            $kept+=$h
        }
        if(!$removed){$entry}
        elseif($Nested -and $kept.Count){$entry['hooks']=$kept; $entry}
    }
    if(!$found -and $Mode -ne 'Remove'){
        if($Nested){@{hooks=@($Handler)}}else{$Handler}
    }
}

# Validate every selected file before modifying any one of them.
$changes=foreach($client in ($Clients | Sort-Object -Unique)){
    $target=$targets[$client]
    $file=Join-Path $ProfileRoot $target[0]
    $raw=if(Test-Path -LiteralPath $file){[IO.File]::ReadAllText($file)}else{$null}
    $cfg=if($null -eq $raw){@{}}else{ConvertFrom-Json -InputObject $raw -AsHashtable -Depth 100}
    if($cfg -isnot [Collections.IDictionary]){throw "Invalid hook config $file"}
    $line="$command --memory-hook $($client.ToLowerInvariant())"
    $handler=@{type='command';command=$line;timeout=8}
    if($client -eq 'gemini'){$handler.timeout=8000; $handler.name='whathaveidone-memory'}
    if($client -eq 'cursor'){
        $handler=@{command=$line}
        if($cfg.Contains('version') -and $cfg.version -ne 1){throw "Unsupported Cursor hook version in $file"}
        if($Mode -ne 'Remove'){$cfg['version']=1}
    }
    $section=if($client -eq 'antigravity'){'whathaveidone-memory'}else{'hooks'}
    if(!$cfg.Contains($section)){
        if($Mode -eq 'Remove'){continue}
        $cfg[$section]=@{}
    }
    $events=$cfg[$section]
    if($events -isnot [Collections.IDictionary]){throw "Invalid $section in $file"}
    $modified=$false
    foreach($event in $target[1..($target.Count-1)]){
        if(!$events.Contains($event)){
            if($Mode -eq 'Remove'){continue}
            $events[$event]=@()
        }
        $entries=$events[$event]
        if($entries -isnot [array]){throw "Invalid $event in $file"}
        if($client -eq 'antigravity' -and $entries.Count -and $entries.command -notcontains $line){
            throw "Conflicting Antigravity memory hook in $file"
        }
        $nested=$client -notin 'cursor','antigravity'
        $before=ConvertTo-Json -InputObject $entries -Depth 100 -Compress
        $next=@(Update-WhidHandlers $entries $line $handler $nested)
        if((ConvertTo-Json -InputObject $next -Depth 100 -Compress) -ceq $before){continue}
        $modified=$true
        if($next.Count){$events[$event]=$next}else{$events.Remove($event)}
    }
    if(!$modified){continue}
    if(!$events.Count){$cfg.Remove($section)}
    [pscustomobject]@{File=$file;Original=$raw;Json=($cfg|ConvertTo-Json -Depth 100)}
}
if($Mode -eq 'Check'){
    [pscustomobject]@{ExecutablePresent=(Test-Path -LiteralPath $exe);PendingFiles=@($changes | ForEach-Object {$_.File})}
    return
}
if($Mode -eq 'Install'){
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    foreach($suffix in 'dll','runtimeconfig.json','deps.json','exe'){
        $src=Join-Path $Build "WhatHaveIDone.$suffix"
        $out=if($suffix -eq 'exe'){$exe}else{Join-Path $dest "WhatHaveIDone.$suffix"}
        if(!(Test-Path -LiteralPath $out) -or (Get-FileHash $src).Hash -ne (Get-FileHash $out).Hash){
            Copy-Item -LiteralPath $src -Destination $out -Force
        }
    }
}
foreach($change in $changes){
    $file=$change.File
    New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
    $tmp="$file.$([guid]::NewGuid()).tmp"
    [IO.File]::WriteAllText($tmp,$change.Json,[Text.UTF8Encoding]::new($false))
    if($null -eq $change.Original){[IO.File]::Move($tmp,$file)}
    else{
        if([IO.File]::ReadAllText($file) -cne $change.Original){throw "Concurrent update in $file"}
        [IO.File]::Replace($tmp,$file,"$file.whid-hooks.bak")
    }
    Write-Output "$Mode $file"
}
