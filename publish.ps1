param([string]$Runtime = 'win-x64', [switch]$Lite)
$ErrorActionPreference = 'Stop'
$taskProject = Join-Path $PSScriptRoot 'src\PhotoFileFilter.App\PhotoFileFilter.App.csproj'
$variant = if ($Lite) { "$Runtime-lite" } else { $Runtime }
$standalone = if ($Lite) { 'false' } else { 'true' }
$taskOutput = Join-Path $PSScriptRoot "artifacts\publish\$variant"
dotnet publish $taskProject -c Release -r $Runtime --self-contained $standalone -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $taskOutput
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $taskOutput -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NOTICE') -Destination $taskOutput -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $taskOutput -Force

$exePath = Join-Path $taskOutput 'PhotoFileFilter.exe'
$fileVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).FileVersion
# Trim trailing .0 if 4 parts (e.g. 1.31.0.0 -> 1.31.0)
$displayVersion = ($fileVersion -split '\.')[0..2] -join '.'
$zipOutput = Join-Path (Split-Path $taskOutput -Parent) "PhotoFileFilter-v$displayVersion-$variant.zip"
if (Test-Path $zipOutput) { Remove-Item $zipOutput -Force }
Compress-Archive -Path "$taskOutput\*" -DestinationPath $zipOutput -Force

Write-Host "Application: $taskOutput\PhotoFileFilter.exe"
Write-Host "Archive:     $zipOutput"
