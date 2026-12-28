#Requires -Version 7.0
$ErrorActionPreference='Stop'
$install=Join-Path $PSScriptRoot '../scripts/Install-MemoryHooks.ps1'
$profilePath=Join-Path ([IO.Path]::GetTempPath()) ("whidtest-"+[guid]::NewGuid().ToString('N'))
$all=@('codex','claude','antigravity','gemini','cursor')
$options=@{Clients=$all;ProfileRoot=$profilePath}
$gemini=Join-Path $profilePath '.gemini/settings.json'
$cursor=Join-Path $profilePath '.cursor/hooks.json'
try {
    New-Item -ItemType Directory -Path (Split-Path $gemini),(Split-Path $cursor) | Out-Null
    Set-Content $gemini '{"security":{"keep":true},"hooks":{"BeforeAgent":[{"hooks":[{"type":"command","command":"keep"}]}]}}'
    Set-Content $cursor '{"version":1,"hooks":{"sessionStart":[{"command":"keep"}]}}'
    if((& $install @options -Mode Check).PendingFiles.Count -ne 5){throw 'missing dry run changes'}
    & $install @options | Out-Null
    if((& $install @options -Mode Check).PendingFiles.Count -ne 0){throw 'not idempotent'}
    $entry=Get-Content $gemini -Raw|ConvertFrom-Json
    if(!$entry.security.keep -or $entry.hooks.BeforeAgent[1].hooks[0].timeout -ne 8000){throw 'Gemini format'}
    $entry=Get-Content $cursor -Raw|ConvertFrom-Json
    if($entry.hooks.sessionStart.Count -ne 2 -or $entry.hooks.postToolUse.Count -ne 1){throw 'Cursor format'}
    & $install @options -Mode Remove | Out-Null
    $entry=Get-Content $gemini -Raw|ConvertFrom-Json
    if(!$entry.security.keep -or $entry.hooks.BeforeAgent.Count -ne 1 -or $entry.hooks.BeforeAgent[0].hooks[0].command -ne 'keep'){throw 'Gemini rollback'}
    $entry=Get-Content $cursor -Raw|ConvertFrom-Json
    if($entry.hooks.sessionStart[0].command -ne 'keep' -or $entry.hooks.postToolUse){throw 'Cursor rollback'}
    if((& $install @options -Mode Check).PendingFiles.Count -ne 5){throw 'incomplete rollback'}
    Set-Content $gemini '{"hooks":{"BeforeAgent":false}}'
    $before=(Get-FileHash $cursor).Hash
    $failed=$false
    try{& $install @options | Out-Null}catch{$failed=$true}
    if(!$failed -or $before -ne (Get-FileHash $cursor).Hash){throw 'invalid input was not rejected atomically'}
    'PASS installation, dry run, reinstallation, preservation, removal, invalid config'
} finally {
    $root=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    if((Split-Path $profilePath) -eq $root -and (Split-Path $profilePath -Leaf) -match '^whidtest-[a-f0-9]{32}$' -and (Test-Path -LiteralPath $profilePath)){
        Remove-Item -LiteralPath $profilePath -Recurse -Force
    }
}
