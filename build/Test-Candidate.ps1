[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9]+$')][string]$Task = 'All',
    [ValidateSet('G01','G02','G03','G04','G05','G06','G07')][string]$Gate,
    [ValidateSet('Development','SelfContained')][string]$Mode = 'Development',
    [switch]$IncludeLoad,
    [switch]$PacedSoak,
    [switch]$Legacy,
    [switch]$LogicalDpi,
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Invoke-Sdk.ps1')
$area = switch -Regex ($Task) {
    '^(Capture|F01|F04|F05|C01|C02|C05)$' { 'Capture' }
    '^(Protocol|F02|F06|P0[1-57]|V0[1-4]|D0[125])$' { 'Protocol' }
    '^(Views|F07|C03|P06|V05|D03|R03|R04)$' { 'Views' }
    '^(Analysis|D04|R0[1256]|X0[12]|A0[12])$' { 'Analysis' }
    '^(All|L01|C04|G0[1-7])$' { 'All' }
    default { throw "No C# suite for $Task" }
}
if ($Gate) { $area='All' }
$run = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ("..\.build\$Task\" + [Guid]::NewGuid().ToString('N'))))
$bin = Join-Path $run 'test'
$watch = [Diagnostics.Stopwatch]::StartNew()
Invoke-DiagnosticsSdk -Run $run -Arguments @('build','tests/Runner.csproj','-c','Release','-o',$bin,"-p:Area=$area")
if ($CompileOnly) { return }
$cli = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$dotnet = if ($cli) { $cli.Source } else { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
$rest = @()
if ($LogicalDpi) { $rest += '--logical-dpi' }
if ($IncludeLoad -or $Task -eq 'C04' -or $PacedSoak) { $rest += '--load' }
if ($PacedSoak) {
    if ($area -ne 'All') { throw 'Use -Task All with -PacedSoak.' }
    $rest += '--paced-soak'
}
if ($Legacy) {
    if ($area -ne 'All') { throw 'Use -Task All with -Legacy.' }
    $result = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-Recording.ps1')
    $result | Write-Output
    if ($LASTEXITCODE -ne 0) { throw 'Legacy recording test failed' }
    $path = $result | Where-Object { $_ -like 'Logs and UI renders: *' } | Select-Object -Last 1
    if (!$path) { throw 'Missing generated legacy fixture' }
    $rest += @('--legacy', ($path -replace '^Logs and UI renders: ', ''))
}
Push-Location -LiteralPath (Join-Path $PSScriptRoot '..')
try {
    & $dotnet (Join-Path $bin 'Runner.dll') $run @rest
    if ($LASTEXITCODE -ne 0) { throw "Failed $area tests" }
    if ($Legacy) {
        $rows = @(Import-Csv -LiteralPath (Join-Path $run 'legacy-roundtrip.csv'))
        if ($rows.Count -ne 523 -or @($rows[0].PSObject.Properties).Count -ne 15 -or
            $rows[0].destination -ne '255' -or $rows[2].destination -ne 'global' -or
            $rows[2].pgn -ne '61714' -or $rows[522].remote -ne '1') { throw 'Legacy CSV round-trip mismatch' }
        $original = @(Import-Csv -LiteralPath (Join-Path $rest[-1] 'traffic with spaces.csv'))
        foreach ($column in $original[0].PSObject.Properties.Name) {
            if ($column -eq 'pgn_description') { continue } # Regenerated using the current catalog
            for ($i=0; $i -lt $rows.Count; $i++) {
                if ($rows[$i].$column -cne $original[$i].$column) { throw "Row $i changed in $column" }
            }
        }
        Write-Output 'PASS C# export read by PowerShell, 523 rows and 15 columns'
    }
    if ($Gate) {
        $exe = Join-Path $run 'isolated\NMEA2000Diagnostics.exe'
        & (Join-Path $PSScriptRoot 'Build-Candidate.ps1') -Gate $Gate -Mode $Mode -OutputPath $exe
        $smoke = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--smoke' -WindowStyle Hidden -PassThru
        try {
            if (!$smoke.WaitForExit(30000)) { $smoke.Kill(); throw 'Smoke launch timed out' }
            if ($smoke.ExitCode -ne 0) { throw "Smoke failure $($smoke.ExitCode)" }
        } finally { $smoke.Dispose() }
        Write-Output "PASS $Gate $Mode isolated EXE"
        if ($Gate -eq 'G07') {
            & (Join-Path $PSScriptRoot 'Test-FFmpegBundle.ps1') -Path $exe
            & (Join-Path $PSScriptRoot 'Test-Mcp.ps1') -Path $exe
        }
    }
} finally { Pop-Location }
Write-Output ("Finished in {0:N1}s" -f $watch.Elapsed.TotalSeconds)
