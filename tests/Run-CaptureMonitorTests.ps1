param([switch]$VirtualCable,[switch]$Observe)
$ErrorActionPreference='Stop'
$bin=Join-Path (Split-Path $PSScriptRoot) 'build'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
$exe=Join-Path $bin 'CaptureMonitorTest.exe'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 /define:CAPTURE_TEST "/out:$exe" "$PSScriptRoot\..\windows\CaptureMonitor.cs" "$PSScriptRoot\CaptureMonitorTest.cs"
if($LASTEXITCODE -ne 0){throw 'CaptureMonitor test build failed'}
if($Observe){& $exe --observe}elseif($VirtualCable){& $exe --virtual}else{& $exe}
if($LASTEXITCODE -ne 0){throw 'CaptureMonitor test failed'}
