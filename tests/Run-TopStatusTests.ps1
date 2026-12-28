param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-[0-9]+$')][string]$Serial,
    [string]$Sdk=$env:ANDROID_HOME,
    [string]$Jdk=$env:JAVA_HOME,
    [switch]$WithOpus
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot
$lib="$Sdk\platforms\android-36\android.jar"
if(!(Test-Path -LiteralPath $lib)){$lib="$root\build\platforms\android-36\android.jar"}
$env:JAVA_HOME=$Jdk
$env:Path="$Jdk\bin;$Sdk\platform-tools;$Sdk\build-tools\35.0.0;"+$env:Path
if((adb -s $Serial shell getprop ro.kernel.qemu) -ne '1'){throw 'Emulator only'}
$work="$root\build\tmp\status-tests"
New-Item -ItemType Directory -Force "$work\classes" | Out-Null
Push-Location $work
try {
    # Self-instrumenting package. Keep it independent of the app, its data and signing key.
    @'
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="local.mic.relay.tests">
    <uses-sdk android:minSdkVersion="26" android:targetSdkVersion="35"/>
    <application android:label="MicRelay Tests" android:allowBackup="false" android:testOnly="true"/>
    <instrumentation android:name="local.mic.relay.TopStatusTest" android:targetPackage="local.mic.relay.tests"/>
    <instrumentation android:name="local.mic.relay.CodecProbe" android:targetPackage="local.mic.relay.tests"/>
</manifest>
'@ | Set-Content -Encoding utf8 AndroidManifest.xml
    aapt2.exe compile --dir "$root\android\res" -o res.zip
    aapt2.exe link -o test.apk -I $lib --manifest AndroidManifest.xml --custom-package local.mic.relay --java gen res.zip
    javac.exe -encoding UTF-8 --release 8 -classpath $lib -d classes "$root\android\TopStatus.java" "$PSScriptRoot\TopStatusTest.java" "$root\android\OpusWriter.java" "$PSScriptRoot\CodecProbe.java" gen\local\mic\relay\R.java
    jar.exe cf test.jar -C classes .
    d8.bat --min-api 26 --lib $lib --output . test.jar
    aapt.exe add test.apk classes.dex
    if($WithOpus){
        $abi=(adb -s $Serial shell getprop ro.product.cpu.abi).Trim()
        if($abi -notin 'x86_64','x86','arm64-v8a','armeabi-v7a'){throw 'Unsupported ABI'}
        New-Item -ItemType Directory -Force "lib/$abi" | Out-Null
        Copy-Item -LiteralPath "$root/build/codecs/$abi/libmicopus.so" -Destination "lib/$abi/libmicopus.so" -Force
        aapt.exe add test.apk "lib/$abi/libmicopus.so"
    }
    zipalign.exe -P 16 -f 4 test.apk aligned.apk
    if(!(Test-Path -LiteralPath .\test-only.p12)){
        keytool.exe -genkeypair -keystore test-only.p12 -storepass android -alias debug -keyalg RSA -validity 365 -dname CN=EmulatorTest
    }
    apksigner.bat sign --ks test-only.p12 --ks-pass pass:android --out instrument.apk aligned.apk
    adb -s $Serial install --no-incremental -t -r instrument.apk
    $result=adb -s $Serial shell am instrument -w local.mic.relay.tests/local.mic.relay.TopStatusTest
    $result
    if(!($result -match 'result=PASS:') -or !($result -match 'INSTRUMENTATION_CODE: -1')){throw 'Notification tests failed'}
    if($WithOpus){
        $result=adb -s $Serial shell am instrument -w local.mic.relay.tests/local.mic.relay.CodecProbe
        $encoded=($result -match '^INSTRUMENTATION_RESULT: packets=') -replace '^INSTRUMENTATION_RESULT: packets=',''
        if(!$encoded -or !($result -match 'INSTRUMENTATION_CODE: -1')){throw 'Android Opus test failed'}
        [IO.File]::WriteAllBytes("$work/sweep.bin",[Convert]::FromBase64String(($encoded -join '')))
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 /out:CodecProbe.exe "/resource:$root\build\codecs\win-x64\micopus.dll,micopus.dll" "$root\windows\OpusDecoder.cs" "$PSScriptRoot\CodecProbe.cs"
        ./CodecProbe.exe "$work/sweep.bin"
        if($LASTEXITCODE){throw 'Windows Opus test failed'}
    }
} finally {Pop-Location}
