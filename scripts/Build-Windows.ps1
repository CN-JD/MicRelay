param([switch]$WithOpus,[switch]$TcpOnly,[string]$Rustc="rustc")
$ErrorActionPreference='Stop'
$wpf="$env:windir\Microsoft.NET\Framework64\v4.0.30319\WPF"
$bin=Join-Path (Split-Path $PSScriptRoot) 'build'
New-Item -ItemType Directory -Force $bin |Out-Null
Add-Type -AssemblyName System.Drawing
$bmp=[Drawing.Bitmap]::new(64,64)
$g=[Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode='AntiAlias'
$brush=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0,109,96))
foreach($x in 2,40){foreach($y in 2,40){$g.FillEllipse($brush,$x,$y,22,22)}}
$g.FillRectangle($brush,13,2,38,60)
$g.FillRectangle($brush,2,13,60,38)
$pen=[Drawing.Pen]::new([Drawing.Color]::FromArgb(205,255,222),5)
$pen.StartCap='Round'
$pen.EndCap='Round'
for($i=0;$i -lt 5;$i++){
    $h=@(4,11,18,8,5)[$i]
    $g.DrawLine($pen,(14+9*$i),(32-$h),(14+9*$i),(32+$h))
}
$g.Dispose()
$icon=[Drawing.Icon]::FromHandle($bmp.GetHicon())
$file=[IO.File]::Create("$bin\mic.ico")
$icon.Save($file)
$file.Dispose()
$icon.Dispose()
$bmp.Dispose()
$pen.Dispose()
$brush.Dispose()
$resources=@("/resource:$PSScriptRoot\..\windows\Window.xaml,window",
             "/resource:$PSScriptRoot\..\licenses\WrenAudio-MIT.txt,WrenAudio-MIT.txt")
if(!$TcpOnly){
    if($Rustc -eq "rustc" -and (Test-Path "$bin\tmp\rust\bin\rustc.exe")){$Rustc="$bin\tmp\rust\bin\rustc.exe"}
    & $Rustc --edition=2021 --crate-type=cdylib -C opt-level=3 -C panic=abort -C strip=symbols "$PSScriptRoot\..\native\media.rs" -o "$bin\media.dll"
    if($LASTEXITCODE -ne 0){throw 'Rust media build failed. Install Rust x64 or pass -TcpOnly.'}
    $resources+="/resource:$bin\media.dll,media.dll"
}
if($WithOpus){
    $resources+="/resource:$bin\codecs\win-x64\micopus.dll,micopus.dll"
    $resources+="/resource:$PSScriptRoot\..\licenses\Opus.txt,Opus.txt"
}
$sources=(Get-ChildItem -LiteralPath "$PSScriptRoot\..\windows" -Filter '*.cs' -File).FullName
& "$wpf\..\csc.exe" /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 "/win32icon:$bin\mic.ico" "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" /r:System.Xaml.dll /r:System.Security.dll @resources "/out:$bin\MicRelay.exe" @sources
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
