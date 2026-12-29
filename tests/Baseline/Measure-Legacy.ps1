# F03. Always run the original program in a fresh Windows PowerShell process.
[CmdletBinding()]
param([ValidateSet('All','Off','Null')] [string]$Mode = 'All', [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$source = Join-Path $root 'NMEA2000Diagnostics.ps1'
if ($Mode -eq 'All') {
    $out = Join-Path $root ('.build\F03\' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($out)
    $legacy = Join-Path $out 'NMEA2000Diagnostics.exe'
    function Invoke-LegacyCheck([string]$script, [string[]]$options) {
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script @options
        if ($LASTEXITCODE) { throw "$script exited with $LASTEXITCODE" }
    }
    Invoke-LegacyCheck (Join-Path $root 'Build-Portable.ps1') @('-OutputPath', $legacy)
    Invoke-LegacyCheck (Join-Path $root 'build\Test-Portable.ps1') @('-ExecutablePath', $legacy)
    Invoke-LegacyCheck (Join-Path $root 'build\Test-Recording.ps1') @()
    foreach ($case in 'Off','Null') {
        Invoke-LegacyCheck $PSCommandPath @('-Mode', $case, '-OutputDirectory', $out)
    }
    Write-Output "Legacy comparison reports in $out"
    return
}

# These two cases match the app's v1.1 test bootstrap, without running a message loop.
$scriptText = [IO.File]::ReadAllText($source)
$entry = '[void][System.Windows.Forms.Application]::Run($form)'
if (!$scriptText.Contains($entry)) { throw 'Unexpected v1.1 entry point.' }
Add-Type -TypeDefinition @'
using System;
public sealed class BaselinePort : IDisposable {
    public bool QueryFault, WriteFault;
    public bool IsOpen = true;
    public int BytesToRead { get { if (QueryFault) throw new Exception("Test query failure"); return 15; } }
    public int Read(byte[] data,int offset,int count) { throw new Exception("Test read failure"); }
    public void Write(byte[] data,int offset,int count) { if (WriteFault) throw new Exception("Test write failure"); }
    public void Close() { IsOpen = false; }
    public void Dispose() { Close(); }
}
'@
Invoke-Expression ($scriptText.Replace($entry, ''))
$uiTimer.Stop()
try {
    [byte[]]$single = @(0xAA,0xE8,0x20,0x12,0xF1,0x09,1,2,3,4,5,6,7,8,0x55)
    [byte[]]$batch = $single * 40
    $Script:SerialPort = New-Object BaselinePort
    $Script:CurrentPort = 'SIMULATED'
    if ($Mode -eq 'Null') {
        $Script:RecordingStartedUtc = [DateTime]::UtcNow
        $Script:Recorder = New-Object CsvTrafficRecorder([IO.Stream]::Null,'test')
    }
    $Script:RxBuffer.AddRange([byte[]]($batch * 15))
    Parse-RxBuffer
    Update-Ui
    Clear-CapturedData
    $measurements = foreach ($pass in 1..3) {
        $prior = $Script:TotalFrames
        $sw = [Diagnostics.Stopwatch]::StartNew()
        foreach ($idx in 1..25) {
            $Script:RxBuffer.AddRange($batch)
            Parse-RxBuffer
        }
        $sw.Stop()
        $refresh = (Measure-Command { Update-Ui }).TotalMilliseconds
        if ($Script:TotalFrames - $prior -ne 1000 -or $Script:RawFrames.Count -ne 500) { throw 'Legacy capture mismatch.' }
        [PSCustomObject]@{Pass=$pass; Frames=1000; ParseMs=$sw.Elapsed.TotalMilliseconds; FramesPerSecond=1000/$sw.Elapsed.TotalSeconds; RefreshMs=$refresh}
    }
    $rows = 0
    if ($Script:Recorder) {
        $Script:Recorder.Dispose()
        $rows = $Script:Recorder.FramesWritten
        if ($rows -ne 3600 -or $Script:Recorder.Error) { throw 'Null writer comparison failed.' }
        $Script:Recorder = $null
    }
    $process = [Diagnostics.Process]::GetCurrentProcess()
    $summary = [ordered]@{
        Command='powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Baseline\Measure-Legacy.ps1'
        SourceHash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        OS=[Environment]::OSVersion.VersionString; Arch=$env:PROCESSOR_ARCHITECTURE
        CPU=$env:PROCESSOR_IDENTIFIER; PeakBytes=$process.PeakWorkingSet64; ProcessorSeconds=$process.TotalProcessorTime.TotalSeconds
        Runtime=[Environment]::Version.ToString(); PowerShell=$PSVersionTable.PSVersion.ToString()
        Destination=$Mode; Input='25 x 40 synthetic eight-byte extended frames at a time, 2 Mbps Silent context, no serial IO, no visible form'
        Measurements=$measurements; WriterRowsIncludingWarmup=$rows
        Compatibility='v1.1 portable and recording tests, 1000 frames per pass and 500 retained raw rows'
    }
    foreach ($metric in 'FramesPerSecond','ParseMs','RefreshMs') {
        $values = @($measurements.$metric | Sort-Object)
        $summary[$metric] = @{Min=$values[0]; Median=$values[1]; Max=$values[2]}
    }
    # Record actual behavior. Defects must not turn into compatibility assertions.
    Clear-CapturedData
    $Script:SerialPort.QueryFault = $true
    Poll-Serial
    Update-Ui
    $differences = [ordered]@{AfterQueryFailure=$Script:StatusLabels['Connection'].Text}
    $Script:SerialPort = New-Object BaselinePort
    Poll-Serial
    $differences.AfterReadFailure = $footerLabel.Text
    $Script:SerialPort = New-Object BaselinePort
    $modeCombo.SelectedItem = 'Normal'
    $Script:SerialPort.WriteFault = $true
    $modeCombo.SelectedItem = 'Silent'
    $differences.FailedModeSelection = "$($modeCombo.SelectedItem) vs $Script:CurrentMode"
    $Script:RxBuffer.AddRange([byte[]]@(0xAA,0xE8,0x20,0xFF,0xEE,0x38,1,2,3,4,5,6,7,8,0x55))
    Parse-RxBuffer
    $differences.BadIdClaims = $Script:Devices.Count
    Clear-CapturedData
    $Script:RxBuffer.AddRange([byte[]]($single * 100))
    Parse-RxBuffer
    Disconnect-Adapter -Quiet
    $Script:SerialPort = New-Object BaselinePort
    $Script:ConnectedUtc = [DateTime]::UtcNow
    Update-Ui
    $differences.EmptyReconnectFramesPerSecond = $Script:StatusLabels['FramesPerSecond'].Text
    $summary.ExpectedDifferences = $differences
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory "$Mode.json") -Encoding UTF8
    $measurements | Format-Table
}
finally {
    if ($Script:Recorder) { $Script:Recorder.Dispose(); $Script:Recorder = $null }
    Disconnect-Adapter -Quiet
    $uiTimer.Dispose()
    $pollTimer.Dispose()
    $recordingToolTip.Dispose()
    $form.Dispose()
}
