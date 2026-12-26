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
& "$wpf\..\csc.exe" /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 "/win32icon:$bin\mic.ico" "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" /r:System.Xaml.dll "/resource:$PSScriptRoot\..\windows\Window.xaml,window" "/out:$bin\MicRelay.exe" "$PSScriptRoot\..\windows\Link.cs" "$PSScriptRoot\..\windows\Receiver.cs"
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
