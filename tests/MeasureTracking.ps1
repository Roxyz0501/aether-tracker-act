param(
    [string]$Plugin = "$PSScriptRoot\..\dist\CharacterTracker.dll",
    [string]$Act = "${env:ProgramFiles(x86)}\Advanced Combat Tracker\Advanced Combat Tracker.exe",
    [int]$Actors = 500,
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe = Join-Path $out 'MeasureTracking.exe'
$path = (Resolve-Path -LiteralPath $Plugin).Path
& $compiler /nologo /optimize+ /platform:x64 "/out:$exe" "/reference:$path" "$PSScriptRoot\MeasureTracking.cs"
if ($LASTEXITCODE) { throw 'Harness compilation failed.' }
& $exe $path (Resolve-Path -LiteralPath $Act).Path $Actors $Verify.IsPresent
if ($LASTEXITCODE) { throw 'Tracking checks failed.' }
