# Render a deterministic reference to a local WAV without using the speaker.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$target=Join-Path $root 'build\bench-voice.wav'
if(Test-Path -LiteralPath $target){throw "Reference already exists: $target"}
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
$voice=New-Object -ComObject SAPI.SpVoice
$file=New-Object -ComObject SAPI.SpFileStream
try{
    $voices=$voice.GetVoices('Language=804')
    if(!$voices.Count){throw 'No Mandarin SAPI voice installed.'}
    $voice.Voice=$voices.Item(0)
    $file.Format.Type=22
    $file.Open($target,3,$false)
    $voice.AudioOutputStream=$file
    foreach($line in Get-Content -Encoding UTF8 -LiteralPath "$root\tests\bench\phrases.txt"){
        $xml='<silence msec="2000"/>'+[Security.SecurityElement]::Escape($line)
        [void]$voice.Speak($xml,8)
    }
    [void]$voice.Speak('<silence msec="2000"/>',8)
    Write-Output $voice.Voice.GetDescription()
    Write-Output $target
} finally {
    $file.Close()
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($voice)
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($file)
}
