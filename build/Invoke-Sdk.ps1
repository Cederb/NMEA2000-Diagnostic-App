# Shared, process-local CLI configuration. Each run has private intermediate files.
function Invoke-DiagnosticsSdk {
    param([string]$Run, [string[]]$Arguments, [switch]$Online)
    $base = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $sdk = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    $exe = if ($sdk) { $sdk.Source } else { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    $settings = @{
        DOTNET_CLI_HOME = (Join-Path $base '.build\sdk-home')
        APPDATA = [IO.Directory]::CreateDirectory((Join-Path $Run 'roaming')).FullName
        LOCALAPPDATA = [IO.Directory]::CreateDirectory((Join-Path $Run 'local')).FullName
        NUGET_PACKAGES = (Join-Path $base '.build\sdk-home\packages')
        NUGET_HTTP_CACHE_PATH = (Join-Path $base '.build\sdk-home\http-cache')
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        DOTNET_NOLOGO = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
    }
    $before = @{}
    Push-Location -LiteralPath $base
    try {
        foreach ($key in $settings.Keys) {
            $before[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
            [Environment]::SetEnvironmentVariable($key,$settings[$key],'Process')
        }
        $cfg = Join-Path $Run 'NuGet.Config'
        $feed = if ($Online) { '<add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>' } else { '' }
        "<configuration><packageSources><clear/>$feed</packageSources></configuration>" | Set-Content -LiteralPath $cfg -Encoding UTF8
        Write-Host "SDK $(& $exe --version) / $Run"
        & $exe @Arguments --artifacts-path (Join-Path $Run 'artifacts') --disable-build-servers "-p:RestoreConfigFile=$cfg"
        if ($LASTEXITCODE -ne 0) { throw "SDK failed. See $Run" }
    }
    finally {
        foreach ($key in $before.Keys) { [Environment]::SetEnvironmentVariable($key,$before[$key],'Process') }
        Pop-Location
    }
}
