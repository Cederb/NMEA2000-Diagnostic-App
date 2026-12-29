[CmdletBinding()]
param([string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'))
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Invoke-Sdk.ps1')
$exe=(Resolve-Path -LiteralPath $Path).Path
$area=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot ("..\.build\Agent\"+[Guid]::NewGuid().ToString('N'))))
$bin=Join-Path $area test
Push-Location (Join-Path $PSScriptRoot '..')
try {
    Invoke-DiagnosticsSdk -Run $area -Arguments @('build','tests/Runner.csproj','-c','Release','-o',$bin,'-p:Area=All')
    & "$env:ProgramFiles\dotnet\dotnet.exe" (Join-Path $bin 'Runner.dll') $area '--suite=AgentTests' '--suite=AgentMediaTests' '--suite=AgentCheckTests' '--suite=MediaIntegrationTests' '--suite=AgentInvestigationTests' '--suite=AgentPatternTests' '--suite=AgentProcedureTests' '--suite=InvestigationLogTests' '--suite=AgentInstrumentTests' '--suite=VesselFaultExampleTests' "--agent-client=$exe"
    if($LASTEXITCODE -ne 0){throw 'Desktop MCP integration failed'}
    & (Join-Path $PSScriptRoot 'Test-McpMedia.ps1') -Path $exe -Fixture (Join-Path $area 'agent-media\synthetic.marine')
    & (Join-Path $PSScriptRoot 'Test-McpMedia.ps1') -Path $exe -Fixture (Join-Path $area 'agent-media\synthetic.marine') -Workshop
    & (Join-Path $PSScriptRoot 'Test-McpMedia.ps1') -Path $exe -Fixture (Join-Path $area 'agent-media\synthetic.marine') -Investigation
} finally {Pop-Location}
