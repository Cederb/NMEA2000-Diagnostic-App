[CmdletBinding()]
param([string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'))
$ErrorActionPreference='Stop'
$root=(New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot ('..\.build\ffmpeg-tests\'+[guid]::NewGuid().ToString('N')))).FullName
$app=(Resolve-Path -LiteralPath $Path).Path
$out=Join-Path $root 'export with spaces.zip'
$start=[Diagnostics.ProcessStartInfo]::new($app)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
$start.WorkingDirectory=$root
$start.Environment['PATH']=[Environment]::SystemDirectory
$start.ArgumentList.Add('--export-ffmpeg')
$start.ArgumentList.Add($out)
$process=[Diagnostics.Process]::Start($start)
try {
    if(!$process.WaitForExit(30000)){$process.Kill();throw 'FFmpeg export timeout'}
    if($process.ExitCode -ne 0){throw "FFmpeg export failed ($($process.ExitCode))"}
} finally {$process.Dispose()}
[xml]$settings=Get-Content -Raw (Join-Path $PSScriptRoot 'ffmpeg\Bundle.targets')
$pins=$settings.Project.PropertyGroup
if((Get-FileHash -LiteralPath $out).Hash -ne $pins.FFmpegBundleDigest){throw 'Wrong embedded FFmpeg archive'}
$zip=[IO.Compression.ZipFile]::OpenRead($out)
try {
    $binaries=@($zip.Entries | Where-Object FullName -Match '\.(exe|com|dll|lib|a|so|bat|cmd)$')
    if($binaries.Count -ne 1 -or $binaries[0].FullName -cne 'ffmpeg.exe'){throw 'Only the static ffmpeg.exe is allowed'}
    $cli=Join-Path $root 'ffmpeg.exe'
    [IO.Compression.ZipFileExtensions]::ExtractToFile($binaries[0],$cli)
    if((Get-FileHash -LiteralPath $cli).Hash -ne $pins.FFmpegCliDigest){throw 'Wrong FFmpeg binary'}
    foreach($name in 'ffmpeg-9.1.tar.xz','ffmpeg-9.1.tar.xz.asc','COPYING.LGPLv2.1','NOTICE.txt','REBUILD.txt','build-static.sh'){
        if(!$zip.GetEntry($name)){throw "Missing $name"}
    }
} finally {$zip.Dispose()}
# These are compiled-in capabilities. Never list or open physical devices.
$before=$env:PATH
try {
    $env:PATH=[Environment]::SystemDirectory
    $license=(& $cli -hide_banner -L 2>&1) -join ' '
    if($LASTEXITCODE -or $license -notmatch 'GNU Lesser General Public' -or $license -notmatch 'version 2\.1'){throw 'Wrong FFmpeg license'}
    $config=(& $cli -hide_banner -buildconf 2>&1) -join ' '
    if($LASTEXITCODE -or $config -match '--enable-(gpl|nonfree|version3|shared|lib)'){throw 'Unexpected FFmpeg configuration'}
    foreach($option in 'enable-static','disable-shared','disable-gpl','disable-nonfree','disable-version3','disable-autodetect','disable-network'){
        if($config -notmatch "--$option\b"){throw "Missing --$option"}
    }
    $compiled=(& $cli -hide_banner -devices 2>&1) -join ' '
    if($LASTEXITCODE -or $compiled -notmatch '\bdshow\b' -or $compiled -notmatch '\blavfi\b'){throw 'Missing capture support'}
    & $cli -hide_banner -nostdin -loglevel error -f lavfi -i 'color=c=red:s=640x360:r=10' -frames:v 1 -c:v mjpeg -f mpjpeg pipe:1 > (Join-Path $root 'synthetic.mjpg')
    if($LASTEXITCODE -or (Get-Item (Join-Path $root 'synthetic.mjpg')).Length -lt 100){throw 'Camera fixture failed'}
    & $cli -hide_banner -nostdin -loglevel error -f lavfi -i 'anullsrc=r=16000:cl=mono' -t 0.1 -c:a pcm_s16le -f s16le pipe:1 > (Join-Path $root 'synthetic.pcm')
    if($LASTEXITCODE -or (Get-Item (Join-Path $root 'synthetic.pcm')).Length -ne 3200){throw 'Microphone fixture failed'}
} finally {$env:PATH=$before}
Write-Output 'PASS standalone FFmpeg export, verified LGPL 2.1+ static CLI, DirectShow capability, generated JPEG and 16 kHz PCM with system-only PATH'
