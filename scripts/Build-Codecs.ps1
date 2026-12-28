param(
    [string]$Ndk=$env:ANDROID_NDK_HOME,
    [string]$CMake='cmake',
    [string]$OpusSource,
    [ValidateSet("All","Android","Windows")][string]$Target='All',
    [string[]]$Abis=@('arm64-v8a','armeabi-v7a','x86_64','x86'),
    [int]$Jobs=6
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$bin=Join-Path $root "build\codecs"
$common=@('-G','Ninja','-S',"$root\native",'-DCMAKE_BUILD_TYPE=Release')
if($OpusSource){
    $local=(Resolve-Path -LiteralPath $OpusSource).Path.Replace('\','/')
    $common+="-DFETCHCONTENT_SOURCE_DIR_OPUS=$local"
}
function Build-MicRelayCodec($name, $options) {
    $out=Join-Path $bin $name
    & $CMake @common -B $out @options
    if($LASTEXITCODE){throw "Configure $name failed"}
    & $CMake --build $out --target micopus --parallel $Jobs
    if($LASTEXITCODE){throw "Build $name failed"}
}
if($Target -ne 'Windows'){
    if(!$Ndk){throw "Set ANDROID_NDK_HOME or pass -Ndk"}
    $toolchain=Join-Path $Ndk 'build\cmake\android.toolchain.cmake'
    foreach($abi in $Abis){
        Build-MicRelayCodec $abi @("-DCMAKE_TOOLCHAIN_FILE=$toolchain","-DANDROID_ABI=$abi",'-DANDROID_PLATFORM=android-26','-DANDROID_STL=none')
    }
}
if($Target -ne 'Android'){
    Build-MicRelayCodec 'win-x64' @()
}
