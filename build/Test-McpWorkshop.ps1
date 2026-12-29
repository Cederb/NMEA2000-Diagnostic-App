[CmdletBinding()]
param(
    [string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'),
    [string]$Samples=(Join-Path $PSScriptRoot '..\dist\Boat-investigation')
)
$ErrorActionPreference='Stop'
$root=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot ('..\.build\Workshop72\'+[guid]::NewGuid().ToString('N')))).FullName
$exe=(Resolve-Path -LiteralPath $Path).Path
$samples=(Resolve-Path -LiteralPath $Samples).Path
$script:seq=0
function Start-WorkshopServer([string[]]$Arguments){
    $start=[Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    $start.StandardOutputEncoding=$start.StandardInputEncoding=[Text.UTF8Encoding]::new($false)
    foreach($a in (@('--mcp','--index-dir',$root,'--report-dir',$root,'--investigation-dir',$root)+$Arguments)){$start.ArgumentList.Add($a)}
    return [Diagnostics.Process]::Start($start)
}
function Stop-WorkshopServer {
    $child.StandardInput.Close()
    if(!$child.WaitForExit(20000)){$child.Kill();throw 'Workshop server did not stop'}
    if($child.ExitCode -ne 0){throw "Workshop server exited with $($child.ExitCode)"}
    $child.Dispose()
}
function Invoke-WorkshopQuery([string]$Name,[hashtable]$Fields=@{}) {
    for($i=0;$i -lt 100;$i++){
        $script:seq++
        $metadata=@{'io.modelcontextprotocol/protocolVersion'='2026-07-28';'io.modelcontextprotocol/clientCapabilities'=@{}}
        $request=@{jsonrpc='2.0';id=$script:seq;method='tools/call';params=@{name="marine_$Name";arguments=$Fields;_meta=$metadata}}
        $child.StandardInput.WriteLine(($request|ConvertTo-Json -Compress -Depth 15))
        $child.StandardInput.Flush()
        $line=$child.StandardOutput.ReadLineAsync()
        if(!$line.Wait(30000) -or !$line.Result){throw "Missing response for $Name"}
        $reply=$line.Result|ConvertFrom-Json -Depth 50
        $result=$reply.result.structuredContent
        if($reply.error -or $reply.result.isError -or !$result.runId){throw "Workshop failed for $Name · $($result.code) $($result.message)"}
        if($result.data.state -notin 'searching','indexing','analyzing'){return $result}
    }
    throw "Timeout for $Name"
}
$child=Start-WorkshopServer @('--capture',(Join-Path $samples 'Incident.marine'),'--media-audio','--media-video','--conditions-dir',$samples)
try {
    $start=Invoke-WorkshopQuery 'open' @{source='captures'}
    $run=@{runId=$start.runId}
    $log=Invoke-WorkshopQuery 'investigation_log' ($run+@{action='create';objective='Private bench 72'})
    $book=$run+@{log=$log.data.log}
    $scan=Invoke-WorkshopQuery 'correlate' ($run+@{condition=$start.data.conditions[0].condition})
    $focus=$run+@{scanId=$scan.data.context.scanId}
    $changes=Invoke-WorkshopQuery 'baseline_compare' $focus
    $nodes=Invoke-WorkshopQuery 'topology' ($focus+@{view='devices'})
    if(!$nodes.data.items.Count -or !$changes.data.context.available){throw 'Topology or reference unavailable'}
    $case=Invoke-WorkshopQuery 'investigation' ($focus+@{action='start';incident=$scan.data.items[0].incident})
    $null=Invoke-WorkshopQuery 'investigation_log' ($book+@{action='append';investigation=$case.data.investigation})
    $pattern=Invoke-WorkshopQuery 'recurring' ($run+@{action='patterns';minimum=1})
    $event=$pattern.data.items | Where-Object kind -eq 'supply_disturbance' | Select-Object -First 1
    if(!$event){throw 'Supply pattern missing'}
    $null=Invoke-WorkshopQuery 'investigation_log' ($book+@{action='append';pattern=$event.pattern})
    $matchesResult=Invoke-WorkshopQuery 'search_history' ($run+@{action='search';key='metric:battery.voltage';below=10.5;group='episodes'})
    if($matchesResult.data.total -ne 1 -or [Math]::Abs($matchesResult.data.items[0].value - 9.2) -gt .0001){throw "Unexpected voltage events · $($matchesResult.data | ConvertTo-Json -Compress -Depth 6)"}
    $media=Invoke-WorkshopQuery 'media_status'
    $checks=@(
        @{kind='signal';metric='battery.voltage';unit='V';startMs=1000;endMs=2000;rule='value';expected=9.2;tolerance=0.1},
        @{kind='visual';preset='digits';startMs=1000;endMs=2000;rule='value';expected=9.2;tolerance=0.1},
        @{kind='audio';frequencyHz=880;startMs=1000;endMs=2500;rule='alarm'},
        @{kind='signal';metric='battery.voltage';unit='V';startMs=3500;endMs=4500;rule='value';expected=12.6;tolerance=0.1},
        @{kind='audio';frequencyHz=880;startMs=3500;endMs=4500;rule='silence'}
    )
    $prep=Invoke-WorkshopQuery 'procedure_prepare' ($run+@{preset='power';expectations=$checks})
    $observe=Invoke-WorkshopQuery 'procedure_evaluate' ($run+@{procedureId=$prep.data.procedureId;startSeconds=11;streamId=$media.data.streamId})
    if($observe.data.outcome -ne 'Pass' -or $observe.data.results.Count -ne 5){throw "Expected five passes · $($observe.data | ConvertTo-Json -Depth 6 -Compress)"}
    $null=Invoke-WorkshopQuery 'investigation_log' ($book+@{action='append';resultId=$observe.data.resultId})
    $save=Invoke-WorkshopQuery 'investigation_log' ($book+@{action='save'})
    if($save.data.entries -ne 3){throw 'Missing log entries'}
    Write-Output 'PASS packaged workshop · topology, baseline, supply pattern, 9.2 V episode and five signal, visual and audio checks'
} finally { Stop-WorkshopServer }
$child=Start-WorkshopServer @()
try {
    $status=Invoke-WorkshopQuery 'status'
    $media=Invoke-WorkshopQuery 'media_status'
    if($media.data.shared -or $status.data.inputs.Count){throw 'Unexpected access'}
    $run=@{runId=$status.runId}
    $copy=Invoke-WorkshopQuery 'investigation_log' ($run+@{action='resume';checkpoint=$save.data.checkpoint})
    $report=Invoke-WorkshopQuery 'investigation_log' ($run+@{action='export';log=$copy.data.log})
    $html=Get-Content -Raw -LiteralPath (Join-Path $root $report.data.file)
    if($copy.data.entries -ne 3 -or $html -notmatch '5 passed' -or $html -match 'Private bench|Incident.marine|<img|Bridge|net_'){throw 'Checkpoint or report mismatch'}
    Write-Output 'PASS separate MCP process · resumed log and redacted report with no capture or media permissions'
} finally { Stop-WorkshopServer }
