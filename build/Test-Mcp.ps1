[CmdletBinding()]
param([string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'),[switch]$ValidateSchemas)
$ErrorActionPreference='Stop'
$start=[System.Diagnostics.ProcessStartInfo]::new()
$start.FileName=(Resolve-Path -LiteralPath $Path).Path
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WindowStyle=[System.Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$start.StandardInputEncoding=[System.Text.UTF8Encoding]::new($false)
$start.StandardOutputEncoding=[System.Text.UTF8Encoding]::new($false)
$sample=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\docs\samples\six-input-simulation.marine')).Path
foreach($argument in @('--mcp','--capture',$sample)){ $start.ArgumentList.Add($argument) }
$indexes=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot ('..\.build\McpContracts\'+[guid]::NewGuid().ToString('N')))).FullName
$start.ArgumentList.Add('--index-dir')
$start.ArgumentList.Add($indexes)
if($ValidateSchemas) {
    $reports=Join-Path $PSScriptRoot ('..\.build\McpContracts\'+[guid]::NewGuid().ToString('N'))
    $reports=[IO.Directory]::CreateDirectory($reports).FullName
    $start.ArgumentList.Add('--report-dir')
    $start.ArgumentList.Add($reports)
    $validated=@{}
}
$child=[System.Diagnostics.Process]::Start($start)
$script:seq=0
function Invoke-MarineRpc([string]$Method,[hashtable]$Parameters,[switch]$Notify,[switch]$ExpectDenied) {
    $request=@{jsonrpc='2.0';method=$Method;params=$Parameters}
    if(!$Notify){$script:seq++; $request.id=$script:seq}
    $child.StandardInput.WriteLine(($request | ConvertTo-Json -Compress -Depth 15))
    $child.StandardInput.Flush()
    if($Notify){return}
    $read=$child.StandardOutput.ReadLineAsync()
    if(!$read.Wait(25000)){throw "MCP timeout for $Method"}
    if(!$read.Result){throw "MCP closed before replying to $Method"}
    $reply=$read.Result | ConvertFrom-Json -Depth 50
    if($reply.id -ne $script:seq -or $reply.error -or
        ($ExpectDenied -and (!$reply.result.isError -or $reply.result.structuredContent.code -ne 'permission' -or $reply.result.content.Count -ne 1)) -or
        (!$ExpectDenied -and $reply.result.isError)){throw "MCP failure for $Method $($Parameters.name) at $script:seq · $($reply.result.structuredContent.code) $($reply.result.structuredContent.message)"}
    return $reply.result
}
function Invoke-MarineTool([string]$Tool,[hashtable]$Arguments=@{},[switch]$ExpectDenied) {
    $name=if($Tool.StartsWith('bench_')){$Tool}else{"marine_$Tool"}
    $reply=Invoke-MarineRpc 'tools/call' @{name=$name;arguments=$Arguments} -ExpectDenied:$ExpectDenied
    if(!$reply.structuredContent -or $reply.content[0].type -ne 'text'){throw "Missing structured output for $Tool"}
    if($ValidateSchemas) {
        $schema=$tools | Where-Object name -eq $name
        if(!(Test-Json -Json ($Arguments | ConvertTo-Json -Compress -Depth 30) -Schema ($schema.inputSchema | ConvertTo-Json -Compress -Depth 30))) {
            throw "Input schema mismatch for $name"
        }
        if(!(Test-Json -Json $reply.content[0].text -Schema ($schema.outputSchema | ConvertTo-Json -Compress -Depth 30))) {
            throw "Output schema mismatch for $name"
        }
        $validated[$name]=$true
    }
    return $reply.structuredContent
}
try {
    $init=Invoke-MarineRpc 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='diagnostic-smoke';version='1'}}
    Invoke-MarineRpc 'notifications/initialized' @{} -Notify
    $prompts=(Invoke-MarineRpc 'prompts/list' @{}).prompts
    $starter=Invoke-MarineRpc 'prompts/get' @{name='diagnose_run'}
    if($prompts.Count -ne 7 -or $prompts.name -notcontains 'investigate_incident' -or $starter.messages[0].content.text -notmatch 'marine_triage' -or
        $prompts.name -notcontains 'validate_equipment'){throw 'Prompt discovery'}
    $tools=(Invoke-MarineRpc 'tools/list' @{}).tools
    if($tools.Count -ne 54 -or ($tools | Where-Object { !$_.outputSchema -or !$_.annotations })){throw 'MCP tool discovery'}
    $media=Invoke-MarineTool 'media_status'
    if($media.data.shared -or $media.data.tracks.Count){throw 'Unexpected media sharing'}
    foreach($tool in 'media_audio','media_frame','media_health') {
        $null=Invoke-MarineTool $tool @{runId=$media.runId;streamId='no-grant'} -ExpectDenied
    }
    $null=Invoke-MarineTool 'media_at_packet' @{runId=$media.runId;streamId='no-grant';network='n1';sequence=1} -ExpectDenied
    $null=Invoke-MarineTool 'media_event' @{runId=$media.runId;streamId='no-grant';kind='tone';windowMs=500;threshold=0.1} -ExpectDenied
    $null=Invoke-MarineTool 'visual_measure' @{runId=$media.runId;streamId='no-grant';preset='digits'} -ExpectDenied
    $null=Invoke-MarineTool 'alarm_analyze' @{runId=$media.runId;streamId='no-grant';windowMs=500} -ExpectDenied
    $serial=Invoke-MarineTool 'open' @{source='serial'}
    $soc=(Invoke-MarineTool 'gateways').data.items[0]
    $wifi=(Invoke-MarineTool 'traffic' @{pgn=129025}).data.items
    if($serial.data.inputs.Count -ne 16 -or $soc.difference -ne 3 -or $wifi.Count -ne 8){throw 'Serial workshop simulation failed'}
    $serialEnd=Invoke-MarineTool 'seek' @{runId=$serial.runId;seconds=13}
    if((Invoke-MarineTool 'gateways').data.items[0].state -ne 'Matched'){throw 'Serial battery recovery missing'}
    Write-Output 'PASS MCP serial workshop · 16 inputs · RAW PGN filter · battery mismatch and recovery'
    $demo=Invoke-MarineTool 'open' @{source='demo'}
    $pinned=@{runId=$demo.runId}
    $monitor=Invoke-MarineTool 'monitor_status' $pinned
    $draft=Invoke-MarineTool 'trigger_prepare' ($pinned+@{join='any';conditions=@(@{kind='below';metric='battery.voltage';unit='V';limit=11.2})})
    if($monitor.data.canArm -or $draft.data.armed -or !$draft.data.valid){throw 'Unexpected arming or invalid trigger proposal'}
    $correlation=Invoke-MarineTool 'correlate' $pinned
    $pinScan=$pinned+@{scanId=$correlation.data.context.scanId}
    $topology=Invoke-MarineTool 'topology' ($pinScan+@{view='devices'})
    if(!$topology.data.items.Count){throw 'Empty topology'}
    $signalsFound=Invoke-MarineTool 'incidents' $pinScan
    $noReference=Invoke-MarineTool 'baseline_compare' $pinScan
    if(!$signalsFound.data.returned -or $noReference.data.context.available){throw 'Missing demo correlation or unexpected baseline'}
    $event=$pinScan+@{incident=$signalsFound.data.items[0].incident}
    $observation=Invoke-MarineTool 'incident_evidence' $event
    $review=Invoke-MarineTool 'investigation' ($event+@{action='start';assessment='uncertain'})
    $caseId=$pinned+@{investigation=$review.data.investigation}
    $plan=Invoke-MarineTool 'report_prepare' $caseId
    $log=Invoke-MarineTool 'investigation_log' ($pinned+@{action='create';objective='Investigate intermittent voltage changes'})
    $logRef=$pinned+@{log=$log.data.log}
    $logged=Invoke-MarineTool 'investigation_log' ($logRef+@{action='append';investigation=$review.data.investigation})
    if($logged.data.entries -ne 1){throw 'Missing investigation log entry'}
    $procedure=Invoke-MarineTool 'procedure_prepare' ($pinned+@{preset='power'})
    $procRef=$pinned+@{procedureId=$procedure.data.procedureId}
    $sim=Invoke-MarineTool 'procedure_simulate' $procRef
    $comparison=Invoke-MarineTool 'procedure_evaluate' ($procRef+@{startSeconds=0})
    if(!$sim.data.resultId -or !$comparison.data.resultId){throw 'Missing procedure result'}
    $null=Invoke-MarineTool 'investigation_log' ($logRef+@{action='append';resultId=$comparison.data.resultId})
    if(!$observation.data.evidence.Count -or $plan.data.context.submitted){throw 'Invalid evidence or unexpected submission'}
    $null=Invoke-MarineTool 'investigation' ($caseId+@{action='submit'})
    Write-Output 'PASS MCP trigger proposal, fault correlation, case review and submission without seeking'
    $pair=(Invoke-MarineTool 'gateways').data.items[0]
    if($demo.data.inputs.Count -ne 6 -or $pair.difference -ne -200){throw 'Missing demo mismatch'}
    $triage=Invoke-MarineTool 'triage' @{runId=$demo.runId}
    $proof=Invoke-MarineTool 'evidence' @{signal=$pair.original}
    $scan=Invoke-MarineTool 'scan' @{throughSeconds=28;query='Gateway Recovered'}
    $sources=Invoke-MarineTool 'equipment' @{query='engine.rpm'}
    $peers=Invoke-MarineTool 'candidates' @{signal=$pair.original}
    $batch=Invoke-MarineTool 'traffic' @{network=$pair.originalReading.network;afterSequence=0;limit=2}
    if(!$triage.data.active -or !$proof.data.frames[0].retained -or $proof.data.frames[0].rawHex -or
       !$scan.data.context.matched -or $scan.elapsedSeconds -ne 17 -or !$sources.data.returned -or
       !$peers.data.returned -or !$batch.data.nextSequence){throw 'Diagnostic drill-down failed'}
    Write-Output 'PASS MCP triage, packet evidence, equipment, candidates, traffic cursor and isolated replay scan'
    $history=(Invoke-MarineTool 'history' @{signal=$pair.original;limit=3}).data.items
    if($history.Count -ne 3){throw 'Missing signal trace'}
    $late=Invoke-MarineTool 'seek' @{runId=$demo.runId;seconds=28}
    if((Invoke-MarineTool 'gateways').data.items[0].state -ne 'Matched'){throw 'Missing recovery'}
    if($ValidateSchemas) {
        foreach($tool in 'status','findings','energy','switches','summary','catalog') {
            $null=Invoke-MarineTool $tool
        }
        $null=Invoke-MarineTool 'packet' @{network=$pair.originalReading.network;sequence=$pair.originalReading.sequence}
        $null=Invoke-MarineTool 'compare' @{runId=$demo.runId;original=$pair.original;translated=$pair.translated;tolerance=50;maxOffset=1.2}
        $report=Invoke-MarineTool 'report' @{runId=$demo.runId}
        if(!(Test-Path -LiteralPath (Join-Path $reports $report.data.file))){throw 'Missing MCP report'}
        if([IO.File]::ReadAllText((Join-Path $reports $report.data.file)) -notmatch 'Reviewed investigations'){throw 'Missing redacted case'}
        $null=Invoke-MarineTool 'unlink' @{runId=$demo.runId;translated=$pair.translated}
    }
    $recording=Invoke-MarineTool 'open' @{source='captures'}
    function Invoke-IndexedQuery([string]$Tool,[hashtable]$Query) {
        for($tries=0;$tries -lt 40;$tries++){
            $received=Invoke-MarineTool $Tool $Query
            if($received.data.state -notin 'indexing','searching','analyzing'){return $received}
        }
        throw "Timed out waiting for $Tool"
    }
    $streamResult=Invoke-IndexedQuery 'search_history' @{runId=$recording.runId;action='streams'}
    if(!$streamResult.data.items.Count){throw 'Recording streams missing'}
    $recurring=Invoke-IndexedQuery 'recurring' @{runId=$recording.runId;action='patterns';minimum=1}
    $matchesResult=Invoke-IndexedQuery 'search_history' @{runId=$recording.runId;action='search';key='metric:engine.rpm';above=100}
    if(!$matchesResult.data.items.Count){throw 'Indexed RPM query failed'}
    $after=Invoke-MarineTool 'seek' @{runId=$recording.runId;seconds=17}
    $rpm=(Invoke-MarineTool 'signals' @{query='engine.rpm'}).data.items
    if($rpm.Count -ne 5 -or $after.elapsedSeconds -ne 17 -or $after.runId -eq $demo.runId){throw 'Capture selection failed'}
    $cap=Invoke-MarineTool 'bench_capabilities'
    if($cap.data.physical -or $cap.data.tracks.Count -ne 2){throw 'Bench limits or source filter'}
    $trial=Invoke-MarineTool 'bench_prepare' @{runId=$cap.runId;mode='hybrid';track=1;start=16;gatewayOffset=-200;steps=@(@{seconds=4;rpm=2100})}
    $ref=@{runId=$cap.runId;planId=$trial.data.planId}
    $preview=Invoke-MarineTool 'bench_preview' $ref
    if($preview.data.checks[0].observed -ne 1900 -or $preview.data.excluded -le 0){throw 'Bench preview'}
    $ref.executionId='portable-bench'
    $bench=Invoke-MarineTool 'bench_run' $ref
    $checked=Invoke-MarineTool 'bench_results' @{planId=$ref.planId;executionId=$ref.executionId}
    if($bench.data.state -ne 'Completed' -or $checked.data.items[0].outcome -ne 'Fail' -or $checked.data.items[0].maxError -ne 200){throw 'Missing simulated translation error'}
    $failed=Invoke-MarineTool 'bench_results' @{planId=$ref.planId;executionId=$ref.executionId;failedOnly=$true}
    if(!$failed.data.matched -or $failed.data.summary.failed -ne $failed.data.matched){throw 'Bench failure summary'}
    $trace=Invoke-MarineTool 'open' @{source='bench'}
    $cursor=Invoke-MarineTool 'seek' @{runId=$trace.runId;seconds=2.2}
    $speed=(Invoke-MarineTool 'signals' @{query='engine.rpm'}).data.items
    $alarm=(Invoke-MarineTool 'signals' @{query='engine.lowOilPressure'}).data.items
    if($speed.Count -ne 2 -or $speed.value -notcontains 2100 -or $speed.value -notcontains 1900 -or !$alarm[0].alarm){throw 'Virtual recording round trip'}
    Write-Output 'PASS MCP bench · two engine tracks · hybrid re-encoding · -200 rpm error · preserved oil warning'
    $nav=Invoke-MarineTool 'bench_prepare' @{runId=$trace.runId;mode='signals';preset='Autopilot inputs';steps=@(@{seconds=5})}
    $scenario=@{runId=$trace.runId;planId=$nav.data.planId}
    $planned=Invoke-MarineTool 'bench_preview' $scenario
    if($planned.data.checkCount -ne 10 -or $planned.data.pgns -contains 127488 -or $planned.data.pgns -contains 127237){throw 'Unexpected PGNs'}
    $scenario.executionId='sensor-test'
    $started=Invoke-MarineTool 'bench_run' $scenario
    $log=Invoke-MarineTool 'open' @{source='bench'}
    $cursor=Invoke-MarineTool 'seek' @{runId=$log.runId;seconds=3}
    $sensors=(Invoke-MarineTool 'signals' @{limit=40}).data.items
    foreach($metric in 'navigation.heading','navigation.sog','navigation.cog','wind.angle','wind.speed'){
        if ($sensors.metric -notcontains $metric){throw "Missing virtual sensor $metric"}
    }
    if ($sensors.metric -contains 'navigation.latitude'){throw 'Private measurements exposed'}
    $heading=$sensors | Where-Object metric -eq 'navigation.heading' | Select-Object -First 1
    $checks=@(@{signal=$heading.signal;windowMs=1000;rule='value';expected=$heading.value;tolerance=2.0},
              @{signal=$heading.signal;windowMs=1000;rule='value';expected=175;tolerance=1.0})
    $evaluate=Invoke-MarineTool 'test_evaluate' @{runId=$log.runId;checks=$checks}
    if(!$evaluate.data.simulated -or $evaluate.data.logged -or $evaluate.data.items[0].outcome -ne 'Pass' -or
       $evaluate.data.items[1].outcome -ne 'Fail'){throw 'Response window verdict mismatch'}
    $record=@{runId=$log.runId;requestId='heading-1';checks=$checks}
    $null=Invoke-MarineTool 'test_log' $record
    $null=Invoke-MarineTool 'test_log' $record
    $results=Invoke-MarineTool 'test_results' @{runId=$log.runId}
    if($results.data.returned -ne 2){throw 'Duplicate service results'}
    Write-Output 'PASS MCP response windows and idempotent service test logging'
    Write-Output 'PASS MCP sensor test · heading, course, speed and wind · minimized projection'
    $samplePlan=(Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\docs\samples\mixed-instruments.json') -Raw | ConvertFrom-Json -AsHashtable).plan
    $samplePlan.runId=$log.runId
    $mixed=Invoke-MarineTool 'bench_prepare' $samplePlan
    $mixedRef=@{runId=$log.runId;planId=$mixed.data.planId}
    $preflight=Invoke-MarineTool 'bench_preview' $mixedRef
    if($preflight.data.checkCount -ne 42){throw 'Mixed instrument preview'}
    $mixedRef.executionId='mixed-example'
    $result=Invoke-MarineTool 'bench_run' $mixedRef
    $part1=Invoke-MarineTool 'bench_results' @{planId=$mixedRef.planId;executionId=$mixedRef.executionId;limit=40}
    $part2=Invoke-MarineTool 'bench_results' @{planId=$mixedRef.planId;executionId=$mixedRef.executionId;offset=$part1.data.nextOffset}
    $all=@($part1.data.items)+@($part2.data.items)
    if($all.Count -ne 42 -or @($all | Where-Object outcome -ne 'Pass').Count){throw 'Mixed signal checks'}
    $mixedTrace=Invoke-MarineTool 'open' @{source='bench'}
    $cursor=Invoke-MarineTool 'seek' @{runId=$mixedTrace.runId;seconds=12}
    if($cursor.data.inputs.Count -ne 4){throw 'Mixed trace inputs'}
    Write-Output 'PASS mixed instruments · 42 comparisons · NMEA 2000, J1939, CAN 11 and simulated gateway'
    if($ValidateSchemas) {
        $draft=Invoke-MarineTool 'bench_prepare' @{runId=$cursor.runId;mode='synthetic';steps=@(@{seconds=5;rpm=1200})}
        $trial=@{runId=$cursor.runId;planId=$draft.data.planId}
        $null=Invoke-MarineTool 'bench_preview' $trial
        $trial.executionId='virtual-stop'
        $null=Invoke-MarineTool 'bench_run' ($trial+@{paced=$true})
        $null=Invoke-MarineTool 'bench_status'
        $null=Invoke-MarineTool 'bench_stop' $trial
        $missing=@($tools.name | Where-Object { !$validated.ContainsKey($_) })
        if($missing.Count){throw "Untested schemas $missing"}
        Write-Output "PASS input and output schema checks for $($validated.Count) offline tools"
    }
    $discover=Invoke-MarineRpc 'server/discover' @{_meta=@{'io.modelcontextprotocol/protocolVersion'='2026-07-28';'io.modelcontextprotocol/clientCapabilities'=@{}}}
    if($discover.supportedVersions -notcontains '2026-07-28'){throw 'Missing discovery'}
    $child.StandardInput.Close()
    if(!$child.WaitForExit(10000) -or $child.ExitCode -ne 0){throw 'Bad MCP exit'}
    if($child.StandardOutput.ReadToEnd().Trim() -or $child.StandardError.ReadToEnd().Trim()){throw 'Unexpected additional output'}
    Write-Output "PASS MCP stdio $($init.serverInfo.version) · $($tools.Count) offline tools · 6 inputs · -200 rpm and recovery · 5 replayed speed signals · clean EOF"
} finally {
    if(!$child.HasExited){$child.Kill()}
    $child.Dispose()
}
