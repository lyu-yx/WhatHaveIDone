$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$buildHome = Join-Path $root '.buildhome'
$localDirs = @((Join-Path $buildHome 'Roaming\NuGet'), (Join-Path $buildHome 'Local'))
New-Item -ItemType Directory -Force -Path $localDirs | Out-Null

$specialFolders = @{
    'ProgramFiles' = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    'ProgramFiles(x86)' = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
    'CommonProgramFiles' = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonProgramFiles)
    'CommonProgramFiles(x86)' = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonProgramFilesX86)
}
$overrides = @{
    'APPDATA' = Join-Path $buildHome 'Roaming'
    'LOCALAPPDATA' = Join-Path $buildHome 'Local'
}
foreach ($entry in $specialFolders.GetEnumerator()) {
    if (-not [string]::IsNullOrWhiteSpace($entry.Value)) { $overrides[$entry.Key] = $entry.Value }
}
$previous = @{}
foreach ($name in $overrides.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    foreach ($entry in $overrides.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process') }
    Push-Location $root
    try {
        dotnet restore '.\WhatHaveIDone.csproj' --configfile '.\NuGet.Config'
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed: $LASTEXITCODE" }
        dotnet publish '.\WhatHaveIDone.csproj' -c Release --no-restore -o '.\release-stage-v4.0.0-rc.6'
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }
    }
    finally { Pop-Location }
}
finally {
    foreach ($name in $overrides.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
Write-Host "Built: $(Join-Path $root 'release-stage-v4.0.0-rc.6\WhatHaveIDone.exe')"
