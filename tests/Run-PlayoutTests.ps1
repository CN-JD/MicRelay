$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
New-Item -ItemType Directory -Force "$root\build" | Out-Null
$exe=Join-Path $root 'build\PlayoutTest.exe'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$exe" "$root\windows\Playout.cs" "$PSScriptRoot\PlayoutTest.cs"
if($LASTEXITCODE -ne 0){throw 'Playout test build failed'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Playout test failed'}
