param([string]$Jdk=$env:JAVA_HOME)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$classes=Join-Path $root 'build\tmp\stream-tests'
$javac=if($Jdk){"$Jdk\bin\javac.exe"}else{'javac.exe'}
$java=if($Jdk){"$Jdk\bin\java.exe"}else{'java.exe'}
New-Item -ItemType Directory -Force $classes | Out-Null

# Plain JVM tests, using the same Java release target as the Android build.
$sources=@(
    "$root\android\QuietGate.java"
    "$root\android\StreamPolicy.java"
    "$PSScriptRoot\QuietGateTest.java"
    "$PSScriptRoot\StreamPolicyTest.java"
)
& $javac -encoding UTF-8 --release 8 -Xlint:-options -d $classes @sources
if($LASTEXITCODE -ne 0){throw 'Stream test compilation failed'}
foreach($test in 'QuietGateTest','StreamPolicyTest'){
    & $java -cp $classes "local.mic.relay.$test"
    if($LASTEXITCODE -ne 0){throw "$test failed"}
}
