param(
    [Parameter(Position=0)]
    [ValidateSet('Devices','Latency','Lock','Wake','Power','Score','Report','Test')]
    [string]$Action='Devices',
    [string]$Label,
    [int]$Speaker=-1,
    [int]$Cable=-1,
    [int]$Count,
    [int]$Every,
    [int]$Minutes=60,
    [string]$Serial,
    [string]$Adb='adb',
    [string]$Transcript,
    [string]$Python
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$bench=Join-Path $root 'tests\bench'
$results=Join-Path $root 'build\bench-results'
$runtime=Join-Path $root 'build\bench-env\Scripts\python.exe'
if($Action -eq 'Report'){
    if(!(Test-Path -LiteralPath $results)){Write-Output 'No results yet.';return}
    $rows=foreach($file in Get-ChildItem -LiteralPath $results -Filter '*.json' -File | Sort-Object Name){
        $r=Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName | ConvertFrom-Json
        $kind=if($r.mode){$r.mode}elseif($r.source){'power'}else{'score'}
        [pscustomobject]@{
            Label=$r.label; Test=$kind; Minutes=if($r.elapsed_s){[math]::Round($r.elapsed_s/60,1)}
            HeldCable=$r.held_cable; Avg_mA=$r.avg_mA; PctPointsPerHour=$r.pp_per_hour
            Planned=$r.planned; Probes=$r.first.probes; Hits=$r.first.hits; Misses=$r.first.misses
            Invalid=$r.first.invalid; Median_ms=$r.first.median_ms; P95_ms=$r.first.p95_ms
            RetryHits=$r.retry.hits; RetryInvalid=$r.retry.invalid
            CER_pct=if($null -ne $r.cer_percent){[math]::Round($r.cer_percent,2)}
            Exact=$r.exact_sentences; Sentences=$r.sentences; Missed=$r.missed_sentences
            OnsetMismatches=$r.first_char_mismatches; File=$file.Name
        }
    }
    if(!$rows){Write-Output 'No results yet.';return}
    $csv=Join-Path $results 'summary.csv'
    $rows | Export-Csv -LiteralPath $csv -Encoding utf8BOM -NoTypeInformation
    $rows | Format-Table Label,Test,Avg_mA,PctPointsPerHour,Hits,Probes,Median_ms,P95_ms,RetryHits,CER_pct -AutoSize
    Write-Output $csv
    return
}
if(!$Python){$Python=if(Test-Path -LiteralPath $runtime){$runtime}else{'python'}}
$env:PYTHONUTF8='1'
$options=@('-B')
if($Action -eq 'Devices'){
    $options+=@("$bench\probe.py",'--list')
}elseif($Action -eq 'Test'){
    $options+=@('-m','unittest','discover','-s',$bench,'-v')
}else{
    if(!$Label -or $Label -notmatch '^[\p{L}\d][\p{L}\d ._-]{0,64}$'){throw 'Use -Label with a short product, scenario and run name.'}
    $path=Join-Path $results ("{0:yyyyMMdd-HHmmss-fff}-{1}-{2}.json" -f (Get-Date),$Action,$Label)
    switch($Action){
        'Power' {
            $options+=@("$bench\power.py",'--minutes',$Minutes)
            if($Serial){$options+=@('--serial',$Serial,'--adb',$Adb)}else{$options+='--manual'}
            if($Cable -ge 0){$options+=@('--hold-cable',$Cable)}
        }
        'Score' {
            if(!$Transcript){throw 'Specify -Transcript path.txt'}
            $options+=@("$bench\cer.py",'--reference',"$bench\phrases.txt",'--transcript',$Transcript)
        }
        default {
            if($Speaker -lt 0 -or $Cable -lt 0){throw 'Run Devices and specify both -Speaker and -Cable.'}
            $options+=@("$bench\probe.py",'--mode',$Action.ToLowerInvariant(),'--input',$Cable,'--output',$Speaker)
            if($PSBoundParameters.ContainsKey('Count')){$options+=@('--count',$Count)}
            if($PSBoundParameters.ContainsKey('Every')){$options+=@('--every',$Every)}
        }
    }
    $options+=@('--label',$Label,'--out',$path)
    Write-Output $path
}
& $Python @options
if($LASTEXITCODE -ne 0){throw "Benchmark $Action failed"}
