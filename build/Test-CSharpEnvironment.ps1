# Run in Windows PowerShell or PowerShell 7 from the repository. No hardware access.
[CmdletBinding()]
param(
    [switch]$SelfContained,
    [string]$PackageDirectory
)

if ($PackageDirectory) {
    if (!$SelfContained -or !(Test-Path -LiteralPath $PackageDirectory -PathType Container)) {
        throw 'PackageDirectory requires -SelfContained and an existing local NuGet feed directory.'
    }
    $PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
}

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$run = Join-Path $root ('.build\sdk-' + [Guid]::NewGuid().ToString('N'))
$bin = Join-Path $run 'single exe'
$project = Join-Path $PSScriptRoot 'EnvironmentProbe\EnvironmentProbe.csproj'
$cli = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$dotnet = if ($cli) { $cli.Source } else { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (!(Test-Path -LiteralPath $dotnet)) { throw 'The .NET 11 SDK could not be located.' }
$settings = @{
    DOTNET_CLI_HOME = (Join-Path $root '.build\sdk-home')
    APPDATA = [IO.Directory]::CreateDirectory((Join-Path $run 'roaming')).FullName
    LOCALAPPDATA = [IO.Directory]::CreateDirectory((Join-Path $run 'local')).FullName
    DOTNET_NOLOGO = '1'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    NUGET_PACKAGES = (Join-Path $root '.build\sdk-home\packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $root '.build\sdk-home\http-cache')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
}
$previous = @{}
Push-Location -LiteralPath $root
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$settings[$key],'Process')
    }
    $version = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^11\.') { throw 'A stable .NET SDK 11 is required.' }
    Write-Output "Using .NET SDK $version from $dotnet"
    $arguments = @('publish', $project, '--configuration', 'Release', '--runtime', 'win-x64',
        '--output', $bin, '--artifacts-path', (Join-Path $run 'artifacts'),
        '--disable-build-servers', '--self-contained', $SelfContained.IsPresent.ToString().ToLowerInvariant())
    [void][IO.Directory]::CreateDirectory($run)
    $config = Join-Path $run 'NuGet.Config'
    $source = ''
    if ($SelfContained) {
        if ($PackageDirectory) {
            $escapedFeed = [Security.SecurityElement]::Escape($PackageDirectory)
            $source = '<add key="local" value="' + $escapedFeed + '" />'
        } else {
            $source = '<add key="nuget.org" value="https://api.nuget.org/v3/index.json" />'
        }
    } else {
        # The default test uses only SDK packs. No package feed or analyzer download.
        $arguments += '-p:EnableSingleFileAnalyzer=false'
    }
    "<configuration><packageSources><clear/>$source</packageSources></configuration>" |
        Set-Content -LiteralPath $config -Encoding UTF8
    $arguments += "-p:RestoreConfigFile=$config"
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw 'The desktop probe failed to publish.' }
    $exe = Join-Path $bin 'EnvironmentProbe.exe'
    if (!(Test-Path -LiteralPath $exe) -or @(Get-ChildItem -LiteralPath $bin -Force).Count -ne 1) {
        throw 'Expected exactly one EXE in the publish directory.'
    }
    $process = Start-Process -FilePath $exe -WorkingDirectory $bin -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit(20000)) {
            $process.Kill()
            throw 'WinForms probe timed out.'
        }
        if ($process.ExitCode -ne 0) { throw "Probe exit code $($process.ExitCode)" }
    }
    finally { $process.Dispose() }
    $mode = if ($SelfContained) { 'self-contained' } else { 'framework-dependent' }
    Write-Output "PASS - $mode WinForms EXE, timer and clean shutdown. $exe"
}
finally {
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process')
    }
    Pop-Location
}
