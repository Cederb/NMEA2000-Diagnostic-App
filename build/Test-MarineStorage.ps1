[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Invoke-Sdk.ps1')
$area=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot ("..\.build\storage-profile\"+[Guid]::NewGuid().ToString('N'))))
$bin=Join-Path $area 'test'
[IO.Directory]::CreateDirectory($area) | Out-Null
$targets=Join-Path $area 'Storage.targets'
Set-Content -LiteralPath $targets -Value '<Project><ItemGroup><Compile Include="../build/StorageProbe/MarineStorageProfileTests.cs" /></ItemGroup></Project>' -Encoding UTF8
Invoke-DiagnosticsSdk -Run $area -Arguments @('build','tests/Runner.csproj','-c','Release','-o',$bin,'-p:Area=Analysis',"-p:CustomAfterMicrosoftCommonTargets=$targets")
$exe=Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
& $exe (Join-Path $bin 'Runner.dll') $area --suite=MarineStorageProfileTests
if($LASTEXITCODE -ne 0){throw 'Recording profile checks failed'}
