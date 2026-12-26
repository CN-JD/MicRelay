param([string]$Sdk=$env:ANDROID_HOME,[string]$Jdk=$env:JAVA_HOME)
$ErrorActionPreference='Stop'
$env:JAVA_HOME=$Jdk
$env:Path="$Jdk\bin;"+$env:Path
$b="$Sdk\build-tools\35.0.0"
$a="$Sdk\platforms\android-35\android.jar"
$w=Split-Path $PSScriptRoot
$bin=Join-Path $w 'build'
$cls=Join-Path $bin ('c'+[guid]::NewGuid().ToString('N'))
$key=Join-Path $w 'signing'
New-Item -ItemType Directory -Force $cls,$key|Out-Null
function Invoke-BuildStep { $exe,$params=$args; & $exe @params; if($LASTEXITCODE -ne 0){throw "Error $exe"} }
Push-Location $bin
try{
Invoke-BuildStep "$Jdk\bin\javac.exe" -encoding UTF-8 --release 8 -classpath $a -d $cls "$PSScriptRoot\..\android\MainActivity.java"
Invoke-BuildStep "$Jdk\bin\jar.exe" cf app.jar -C $cls .
Invoke-BuildStep "$b\d8.bat" --min-api 26 --lib $a --output . app.jar
Invoke-BuildStep "$b\aapt2.exe" compile --dir "$PSScriptRoot\..\android\res" -o res.zip
Invoke-BuildStep "$b\aapt2.exe" link -o app.apk -I $a --manifest "$PSScriptRoot\..\android\AndroidManifest.xml" res.zip
Invoke-BuildStep "$b\aapt.exe" add app.apk classes.dex
Invoke-BuildStep "$b\zipalign.exe" -f 4 app.apk aligned.apk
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
