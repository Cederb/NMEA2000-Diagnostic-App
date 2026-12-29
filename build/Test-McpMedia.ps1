[CmdletBinding()]
param(
    [string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'),
    [Parameter(Mandatory)][string]$Fixture,
    [switch]$Workshop,
    [switch]$Investigation
)
$ErrorActionPreference='Stop'
$file=(Resolve-Path -LiteralPath $Fixture).Path
if(!$file.EndsWith('\agent-media\synthetic.marine',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Supply the synthetic fixture created by AgentMediaTests.'
}
if($Workshop -and $Investigation){throw 'Choose one scenario per invocation.'}
if($Workshop -or $Investigation) {
    $folder=Split-Path (Split-Path $file -Parent) -Parent
    $relative=if($Investigation){'Boat-investigation\Incident.marine'}else{'Heading-delay\Heading.marine'}
    $file=(Resolve-Path -LiteralPath (Join-Path $folder $relative)).Path
    $reports=[IO.Directory]::CreateDirectory((Join-Path $folder ('workshop-mcp-'+[guid]::NewGuid().ToString('N')))).FullName
}
$start=[System.Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $Path).Path)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WindowStyle=[System.Diagnostics.ProcessWindowStyle]::Hidden
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$start.StandardInputEncoding=[System.Text.UTF8Encoding]::new($false)
$start.StandardOutputEncoding=[System.Text.UTF8Encoding]::new($false)
foreach($item in @('--mcp','--capture',$file,'--media-audio','--media-video')){$start.ArgumentList.Add($item)}
if($Workshop -or $Investigation){$start.ArgumentList.Add('--report-dir');$start.ArgumentList.Add($reports)}
if($Investigation){
    $start.ArgumentList.Add('--baseline')
    $start.ArgumentList.Add((Resolve-Path -LiteralPath (Join-Path $folder 'Boat-reference.baseline.json')).Path)
}
$child=[System.Diagnostics.Process]::Start($start)
$script:mediaSeq=0
function Invoke-MediaTool([string]$Name,[hashtable]$Arguments=@{}) {
    $script:mediaSeq++
    $meta=@{'io.modelcontextprotocol/protocolVersion'='2026-07-28';'io.modelcontextprotocol/clientCapabilities'=@{}}
    $request=@{jsonrpc='2.0';id=$script:mediaSeq;method='tools/call';params=@{name="marine_$Name";arguments=$Arguments;_meta=$meta}}
    $child.StandardInput.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
    $child.StandardInput.Flush()
    $read=$child.StandardOutput.ReadLineAsync()
    if(!$read.Wait(25000) -or !$read.Result){throw "No response for $Name"}
    $rpc=$read.Result | ConvertFrom-Json -Depth 40
    $result=$rpc.result
    $maxLength=if($Investigation){131072}else{8192}
    if($rpc.id -ne $script:mediaSeq -or $rpc.error -or $result.isError -or $result.resultType -ne 'complete' -or
        $result.content[0].type -ne 'text' -or $result.content[0].text.Length -gt $maxLength){
        throw "Unexpected result for $Name ($($result.structuredContent.code), $($result.content[0].text.Length) characters)"
    }
    return $result
}
try {
    $opened=Invoke-MediaTool 'open' @{source='captures'}
    $status=(Invoke-MediaTool 'media_status').structuredContent
    if($opened.structuredContent.privacy -ne 'minimized' -or $status.data.scope -ne 'replay' -or $status.data.tracks.Count -ne 2) {
        throw 'Missing media permission or unexpected private packet access'
    }
    $pin=@{runId=$status.runId;streamId=$status.data.streamId}
    if($Investigation) {
        $run=@{runId=$status.runId}
        $scan=(Invoke-MediaTool 'correlate' $run).structuredContent.data
        $finding=$scan.items | Where-Object kind -eq 'supply_disturbance' | Select-Object -First 1
        if(!$finding -or $scan.context.coverage.inputs -ne 3){throw 'Missing supply disturbance'}
        $review=$run+@{scanId=$scan.context.scanId}
        $evidence=(Invoke-MediaTool 'incident_evidence' ($review+@{incident=$finding.incident})).structuredContent.data
        $changes=(Invoke-MediaTool 'baseline_compare' $review).structuredContent.data.items
        if($changes.kind -notcontains 'baseline_firmware' -or $changes.kind -notcontains 'baseline_skew' -or $evidence.evidence.Count -lt 3){
            throw 'Missing baseline differences or evidence'
        }
        $image=(Invoke-MediaTool 'visual_measure' ($pin+@{seconds=13;preset='digits';expected=9.2;tolerance=0.1})).structuredContent.data
        $sound=(Invoke-MediaTool 'alarm_analyze' ($pin+@{seconds=15;windowMs=5000;threshold=0.1;frequencyHz=880})).structuredContent.data
        if(!$image.reading.reliable -or $image.reading.value -ne 9.2 -or $sound.total -ne 2 -or $sound.repeatMs -ne 400){
            throw 'Wrong display reading or alarm cadence'
        }
        $created=(Invoke-MediaTool 'investigation' ($review+@{action='start';incident=$finding.incident;assessment='consistent'})).structuredContent.data
        $case=$run+@{investigation=$created.investigation}
        $null=Invoke-MediaTool 'investigation' ($case+@{action='add';scanId=$scan.context.scanId;incident=$changes[0].incident})
        foreach($reading in $image,$sound){
            if(!$reading.measurementId){throw 'Missing reliable measurement reference'}
            $null=Invoke-MediaTool 'investigation' ($case+@{action='link';measurementId=$reading.measurementId})
        }
        $preview=(Invoke-MediaTool 'report_prepare' $case).structuredContent.data
        $null=Invoke-MediaTool 'investigation' ($case+@{action='submit'})
        $output=(Invoke-MediaTool 'report' $run).structuredContent.data.file
        $html=[IO.File]::ReadAllText((Join-Path $reports $output))
        if($preview.returned -ne 2 -or $preview.context.measurements.Count -ne 2 -or $html -notmatch 'Reviewed investigations' -or
            $html -notmatch '2 instrument or audio observations' -or $html -match 'SIMULATED PANEL|base64,|Incident\.marine'){
            throw 'Invalid case or private evidence in redacted HTML'
        }
        $child.StandardInput.Close()
        if(!$child.WaitForExit(10000) -or $child.ExitCode -ne 0 -or $child.StandardError.ReadToEnd().Trim() -or
            $child.StandardOutput.ReadToEnd().Trim()){throw 'Unexpected MCP output or exit'}
        Write-Output 'PASS MCP investigation · three networks, baseline, 9.2 V, two alarm pulses 400 ms apart, redacted case'
        return
    }
    if($Workshop) {
        $run=@{runId=$status.runId}
        $null=Invoke-MediaTool 'seek' ($run+@{seconds=5.1})
        $heading=(Invoke-MediaTool 'signals' @{metric='navigation.heading'}).structuredContent.data.items[0]
        $query=$run+@{checks=@(@{signal=$heading.signal;windowMs=1000;rule='value';expected=90;tolerance=0.1})}
        $match=(Invoke-MediaTool 'test_evaluate' $query).structuredContent.data.items[0]
        if($match.outcome -ne 'Pass' -or $match.sequence -ne 46){throw 'Missing heading transition'}
        $pair=(Invoke-MediaTool 'media_at_packet' ($pin+@{network=$heading.network;sequence=$match.sequence})).structuredContent.data
        $tone=(Invoke-MediaTool 'media_event' ($pin+@{seconds=5.1;kind='tone';windowMs=1000;threshold=0.1;frequencyHz=880})).structuredContent.data
        $delay=([datetime]$tone.sampleUtc-[datetime]$match.observedUtc).TotalMilliseconds
        if($tone.state -ne 'detected' -or $tone.sequence -ne 49 -or $pair.video.sequence -ne 46 -or
            $pair.audio.offsetMs -ne 0 -or $delay -ne 300){throw 'Expected synthetic alarm after 300 ms'}
        $entry=$query+@{requestId='heading-90'}
        $null=Invoke-MediaTool 'test_log' $entry
        $null=Invoke-MediaTool 'test_log' $entry
        $list=(Invoke-MediaTool 'test_results' $run).structuredContent.data.items
        $report=(Invoke-MediaTool 'report' $run).structuredContent.data.file
        $html=[IO.File]::ReadAllText((Join-Path $reports $report))
        if($list.Count -ne 1 -or $html -notmatch 'Sequence results' -or $html -notmatch 'Test 01.+<td>Pass</td>' -or
            $html -match 'Test 02|MCP · navigation.heading'){throw 'Expected one redacted report verdict'}
        $child.StandardInput.Close()
        if(!$child.WaitForExit(10000) -or $child.ExitCode -ne 0 -or $child.StandardError.ReadToEnd().Trim() -or
            $child.StandardOutput.ReadToEnd().Trim()){throw 'Unexpected MCP output or exit'}
        Write-Output "PASS MCP workshop · heading packet 46, audio block 49, $delay ms, one redacted check after retry"
        return
    }
    $health=Invoke-MediaTool 'media_health' ($pin+@{seconds=0.25})
    $quality=$health.structuredContent.data.health
    if($health.content.Count -ne 1 -or $quality.video.frames -lt 2 -or $quality.audio.blocks -lt 1 -or
        $quality.audio.dominantHz -lt 990 -or $quality.audio.dominantHz -gt 1010){throw 'Missing synchronized media health'}
    $first=(Invoke-MediaTool 'traffic' @{limit=1}).structuredContent.data.items[0]
    $match=Invoke-MediaTool 'media_at_packet' ($pin+@{network=$first.network;sequence=$first.sequence})
    $paired=$match.structuredContent.data
    if($match.content.Count -ne 1 -or $paired.video.sequence -ne 11 -or $paired.audio.sequence -ne 11 -or
        $paired.video.offsetMs -ne 0 -or $paired.audio.offsetMs -ne 0){throw 'Media alignment at the first packet'}
    Write-Output 'PASS MCP packet time, video alignment and microphone frequency without media bytes'
    $tone=Invoke-MediaTool 'media_event' ($pin+@{seconds=0.3;kind='tone';windowMs=300;threshold=0.25;frequencyHz=1000})
    if($tone.content.Count -ne 1 -or $tone.structuredContent.data.state -ne 'detected' -or
        $tone.structuredContent.data.sequence -ne 11){throw 'Expected initial audio tone'}
    $frame=Invoke-MediaTool 'media_frame' ($pin+@{seconds=0.045})
    $jpeg=[Convert]::FromBase64String($frame.content[1].data)
    if($frame.content.Count -ne 2 -or $frame.content[1].type -ne 'image' -or $frame.content[1].mimeType -ne 'image/jpeg' -or
        $jpeg.Length -ne $frame.structuredContent.data.bytes -or $frame.structuredContent.data.offsetMs -ne -45 -or
        $jpeg[0] -ne 255 -or $jpeg[1] -ne 216 -or $jpeg[-2] -ne 255 -or $jpeg[-1] -ne 217){throw 'Invalid native JPEG'}
    $audio=Invoke-MediaTool 'media_audio' ($pin+@{afterSequence=0})
    $wav=[Convert]::FromBase64String($audio.content[1].data)
    if($audio.content.Count -ne 2 -or $audio.content[1].type -ne 'audio' -or $audio.content[1].mimeType -ne 'audio/wav' -or
        [Text.Encoding]::ASCII.GetString($wav,0,4) -ne 'RIFF' -or [BitConverter]::ToInt32($wav,24) -ne 16000 -or
        $wav.Length -ne 9644 -or !$audio.structuredContent.data.gap -or $audio.structuredContent.data.nextSequence -ne 13) {
        throw 'Incorrect PCM window or missing gap'
    }
    $next=Invoke-MediaTool 'media_audio' ($pin+@{afterSequence=13;metadataOnly=$true})
    if($next.content.Count -ne 1 -or $next.structuredContent.data.skipped -ne 4 -or $next.structuredContent.data.levels.peak -ne 0) {
        throw 'Incorrect metadata-only resumption'
    }
    $gap=Invoke-MediaTool 'media_frame' ($pin+@{seconds=0.55})
    if($gap.content.Count -ne 1 -or $gap.structuredContent.data.state -ne 'gap'){throw 'Stale video returned'}
    $child.StandardInput.Close()
    if(!$child.WaitForExit(10000) -or $child.ExitCode -ne 0 -or $child.StandardError.ReadToEnd().Trim() -or
        $child.StandardOutput.ReadToEnd().Trim()){throw 'Unexpected MCP output or exit'}
    Write-Output 'PASS MCP media stdio · native JPEG, mono WAV, timestamp offset, gap cutoff and metadata-only resumption'
} finally {
    if(!$child.HasExited){$child.Kill()}
    $child.Dispose()
}
