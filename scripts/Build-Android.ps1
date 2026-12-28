param(
    [string]$Sdk=$env:ANDROID_HOME,
    [string]$Jdk=$env:JAVA_HOME,
    [string]$SigningDir,
    [string]$XiaomiAppId,
    [string]$XiaomiBusiness,
    [switch]$XiaomiDebug,
    [switch]$WithOpus
)
$ErrorActionPreference='Stop'
$env:JAVA_HOME=$Jdk
$env:Path="$Jdk\bin;"+$env:Path
$b="$Sdk\build-tools\35.0.0"
$w=Split-Path $PSScriptRoot
$bin=Join-Path $w 'build'
$a="$Sdk\platforms\android-36\android.jar"
if(!(Test-Path -LiteralPath $a)){$a="$bin\platforms\android-36\android.jar"}
if(!(Test-Path -LiteralPath $a)){throw 'Install Android SDK Platform 36 (android.jar).'}
if($XiaomiAppId -or $XiaomiBusiness -or $XiaomiDebug){
    if($XiaomiAppId -notmatch '^[0-9]+$' -or $XiaomiBusiness -notmatch '^[A-Za-z0-9_.-]+$'){
        throw 'Provide both the numeric XiaomiAppId and the approved XiaomiBusiness code.'
    }
}
$cls=Join-Path $bin ('c'+[guid]::NewGuid().ToString('N'))
$key=Join-Path $w 'signing'
if($SigningDir){
    $key=(Resolve-Path -LiteralPath $SigningDir).Path
    if(!(Test-Path "$key\app.p12") -or !(Test-Path "$key\pass.dpapi")){throw 'Missing signing files'}
}
New-Item -ItemType Directory -Force $cls|Out-Null
if(!(Test-Path -LiteralPath $key)){New-Item -ItemType Directory $key | Out-Null}
function Invoke-BuildStep { $exe,$params=$args; & $exe @params; if($LASTEXITCODE -ne 0){throw "Error $exe"} }
Push-Location $bin
try{
$manifest="$w\android\AndroidManifest.xml"
if($XiaomiAppId){
    # Keep credentials specific to this build out of the checked-in manifest.
    [xml]$doc=Get-Content -Raw -Encoding UTF8 -LiteralPath $manifest
    $ns='http://schemas.android.com/apk/res/android'
    $meta=@{
        'com.xiaomi.xms.APP_ID'=$XiaomiAppId
        'com.xiaomi.xms.BUILD_TYPE_DEBUG'=$XiaomiDebug.IsPresent.ToString().ToLowerInvariant()
        'local.mic.relay.XIAOMI_BUSINESS'=$XiaomiBusiness
    }
    foreach($name in $meta.Keys){
        $node=$doc.CreateElement('meta-data')
        [void]$node.SetAttribute('name',$ns,$name)
        [void]$node.SetAttribute('value',$ns,$meta[$name])
        [void]$doc.manifest.application.AppendChild($node)
    }
    $manifest=Join-Path $bin 'AndroidManifest.xiaomi.xml'
    $doc.Save($manifest)
}
Invoke-BuildStep "$b\aapt2.exe" compile --dir "$PSScriptRoot\..\android\res" -o res.zip
Invoke-BuildStep "$b\aapt2.exe" link -o app.apk -I $a --manifest $manifest --java gen res.zip
$sources=(Get-ChildItem -LiteralPath "$w\android" -Filter '*.java' -File).FullName
Invoke-BuildStep "$Jdk\bin\javac.exe" -encoding UTF-8 --release 8 -classpath $a -d $cls @sources "gen\local\mic\relay\R.java"
Invoke-BuildStep "$Jdk\bin\jar.exe" cf app.jar -C $cls .
Invoke-BuildStep "$b\d8.bat" --min-api 26 --lib $a --output . app.jar
Invoke-BuildStep "$b\aapt.exe" add app.apk classes.dex
if($WithOpus){
    foreach($abi in @('arm64-v8a','armeabi-v7a','x86_64','x86')){
        $library="lib/$abi/libmicopus.so"
        New-Item -ItemType Directory -Path "lib/$abi" -Force | Out-Null
        Copy-Item -LiteralPath "codecs/$abi/libmicopus.so" -Destination $library -Force
        Invoke-BuildStep "$b\aapt.exe" add app.apk $library
    }
}
foreach($notice in 'Opus.txt','WrenAudio-MIT.txt'){
    New-Item -ItemType Directory -Path 'assets/licenses' -Force | Out-Null
    Copy-Item -LiteralPath "$w/licenses/$notice" -Destination "assets/licenses/$notice" -Force
    Invoke-BuildStep "$b\aapt.exe" add app.apk "assets/licenses/$notice"
}
Invoke-BuildStep "$b\zipalign.exe" -P 16 -f 4 app.apk aligned.apk
if(!(Test-Path "$key\app.p12")){
    $env:MICPASS=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
    ConvertTo-SecureString $env:MICPASS -AsPlainText -Force|ConvertFrom-SecureString|Set-Content "$key\pass.dpapi"
    Invoke-BuildStep "$Jdk\bin\keytool.exe" -genkeypair -keystore "$key\app.p12" "-storepass:env" MICPASS -alias mic -keyalg RSA -keysize 3072 -validity 10000 -dname CN=MicRelay
}else{
    $env:MICPASS=([pscredential]::new('mic',((Get-Content "$key\pass.dpapi")|ConvertTo-SecureString))).GetNetworkCredential().Password
}
Invoke-BuildStep "$b\apksigner.bat" sign --ks "$key\app.p12" --ks-pass env:MICPASS --out MicRelay.apk aligned.apk
Invoke-BuildStep "$b\apksigner.bat" verify --verbose --print-certs MicRelay.apk
} finally { $env:MICPASS=$null;Pop-Location }
