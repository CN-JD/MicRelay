param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-[0-9]+$')][string]$Serial,
    [string]$Sdk=$env:ANDROID_HOME,
    [string]$Jdk=$env:JAVA_HOME
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot
$env:JAVA_HOME=$Jdk
$env:Path="$Jdk\bin;$Sdk\platform-tools;$Sdk\build-tools\35.0.0;"+$env:Path
$env:PYTHONUTF8='1'
if((adb -s $Serial shell getprop ro.kernel.qemu) -ne '1'){throw 'Emulator only'}
$lib="$Sdk\platforms\android-36\android.jar"
if(!(Test-Path -LiteralPath $lib)){$lib="$root\build\platforms\android-36\android.jar"}
$classes="$root\build\tmp\media-test"
New-Item -ItemType Directory -Force $classes|Out-Null
javac.exe -encoding UTF-8 --release 8 -Xlint:-options -d $classes "$PSScriptRoot\Datagrams.java"
d8.bat --min-api 26 --lib $lib --output "$root\build\relay17test.jar" "$classes\Datagrams.class"
py -B "$PSScriptRoot\media.py" $Serial
