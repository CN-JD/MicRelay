param([string]$Rustc='rustc')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$bin=Join-Path $root 'build'
New-Item -ItemType Directory -Force $bin | Out-Null
if($Rustc -eq 'rustc' -and (Test-Path "$bin\tmp\rust\bin\rustc.exe")){$Rustc="$bin\tmp\rust\bin\rustc.exe"}
& $Rustc --test --edition=2021 "$root\native\media.rs" -o "$bin\MediaTest.exe"
if($LASTEXITCODE){throw 'Native test build failed'}
& "$bin\MediaTest.exe"
if($LASTEXITCODE){throw 'Media tests failed'}
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 /define:TEST_LINK /r:System.Security.dll "/out:$bin\ProtocolTest.exe" "$root\windows\Discovery.cs" "$root\windows\Media.cs" "$root\windows\Link.cs" "$root\windows\OpusDecoder.cs" "$root\tests\LoopbackReceiver.cs" "$root\tests\ProtocolTest.cs" /main:ProtocolTest
if($LASTEXITCODE){throw 'Protocol test build failed'}
& "$bin\ProtocolTest.exe"
if($LASTEXITCODE){throw 'Protocol tests failed'}
