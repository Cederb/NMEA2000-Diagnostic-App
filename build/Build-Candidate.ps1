[CmdletBinding()]
param(
    [ValidateSet('G01','G02','G03','G04','G05','G06','G07')][string]$Gate = 'G07',
    [ValidateSet('Development','SelfContained')][string]$Mode = 'Development',
    [string]$OutputPath,
    [switch]$Online
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Invoke-Sdk.ps1')
$run = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ("..\.build\$Gate\" + [Guid]::NewGuid().ToString('N'))))
$portable = $Mode -eq 'SelfContained'
$bin = Join-Path $run 'publish'
$argsList = @('publish','src/App/Nmea.Diagnostics.csproj','-c','Release','-r','win-x64','-o',$bin,'--self-contained',$portable.ToString().ToLowerInvariant())
if (!$portable) { $argsList += '-p:EnableSingleFileAnalyzer=false' }
Invoke-DiagnosticsSdk -Run $run -Arguments $argsList -Online:$Online
$exe = Join-Path $bin 'NMEA2000Diagnostics.exe'
if (!(Test-Path -LiteralPath $exe) -or @(Get-ChildItem -LiteralPath $bin -Force).Count -ne 1) { throw 'Expected a single EXE.' }
if (!$OutputPath) { $OutputPath = Join-Path $PSScriptRoot "..\dist\NMEA2000Diagnostics-$Mode-preview.exe" }
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ($out -eq [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics.exe'))) { throw 'Preserve the legacy EXE.' }
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))
Copy-Item -LiteralPath $exe -Destination $out
Write-Output ("{0} {1} {2:N0} bytes {3} SHA256 {4}" -f $Gate,$Mode,(Get-Item -LiteralPath $out).Length,$out,(Get-FileHash -LiteralPath $out).Hash)
