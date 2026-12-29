# Maintainer step. Use a fresh, verified release tree built using build-static.sh.
# This script never searches PATH for FFmpeg or redistributes an installed build.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Work,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Work).Path
$src=Join-Path $root 'ffmpeg-9.1'
$cli=Join-Path $src 'ffmpeg.exe'
$checks=@{
    'ffmpeg-9.1.tar.xz'='1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433'
    'ffmpeg-9.1.tar.xz.asc'='8C0BF6017492434E11766C6CC841B30E4A6B31E896EAF813DE0ACD05757FD50E'
    'ffmpeg-devel.asc'='397B3BECEDCD5A98769967FF1FF8501DDC89F8368B8F766E4701377D7DBAABE5'
}
foreach($entry in $checks.GetEnumerator()){
    if((Get-FileHash -LiteralPath (Join-Path $root $entry.Key)).Hash -ne $entry.Value){
        throw "Unexpected source, signature or release key for $($entry.Key)"
    }
}

# Check the build and its import table before running the new CLI.
$config=Get-Content -LiteralPath (Join-Path $src 'config.h') -Raw
$components=Get-Content -LiteralPath (Join-Path $src 'config_components.h') -Raw
foreach($flag in 'STATIC 1','SHARED 0','GPL 0','NONFREE 0','VERSION3 0','FFMPEG 1','FFPLAY 0','FFPROBE 0','NETWORK 0'){
    if($config -notmatch "(?m)^#define CONFIG_$flag\r?$"){throw "Wrong build setting $flag"}
}
foreach($capability in 'DSHOW_INDEV','LAVFI_INDEV','MPJPEG_MUXER','PCM_S16LE_MUXER','MJPEG_ENCODER','PCM_S16LE_ENCODER','PIPE_PROTOCOL'){
    if($components -notmatch "(?m)^#define CONFIG_$capability 1\r?$"){throw "Missing $capability"}
}
if($config -notmatch '#define FFMPEG_LICENSE "LGPL version 2\.1 or later"'){
    throw 'Only LGPL 2.1 or later is permitted'
}
$headers=& objdump.exe -p $cli
if($LASTEXITCODE -or !($headers -match 'file format pei-x86-64')){
    throw 'Expected a Windows x64 executable'
}
$imports=@(foreach($row in $headers){if($row -match 'DLL Name:\s*(\S+)'){$Matches[1]}})
if(!$imports.Count){throw 'No import table'}
foreach($dll in $imports){
    if($dll -notmatch '^(bcrypt|kernel32|ole32|oleaut32|shell32|shlwapi|api-ms-win-crt-[a-z]+-l1-1-0)\.dll$'){
        throw "Unreviewed dependency $dll"
    }
}
$license=(& $cli -hide_banner -L 2>&1) -join "`n"
if($LASTEXITCODE -or $license -notmatch 'GNU Lesser General Public' -or $license -notmatch 'version 2\.1 of the License'){
    throw 'Wrong FFmpeg license'
}
$version=(& $cli -version 2>&1) -join "`n"
if($LASTEXITCODE -or $version -notmatch '^ffmpeg version 9\.1 ' -or $version -match '--enable-(gpl|nonfree|version3|shared|lib)'){
    throw 'Unexpected FFmpeg version or optional library'
}
foreach($option in 'enable-static','disable-shared','disable-gpl','disable-nonfree','disable-version3','disable-autodetect','disable-network','disable-everything'){
    if($version -notmatch "--$option\b"){throw "Missing --$option"}
}
$stage=(New-Item -ItemType Directory -Path (Join-Path $root ([guid]::NewGuid().ToString('N')))).FullName
foreach($file in $checks.Keys){Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stage}
foreach($file in 'ffmpeg.exe','COPYING.LGPLv2.1','COPYING.GPLv3','LICENSE.md'){
    Copy-Item -LiteralPath (Join-Path $src $file) -Destination $stage
}
foreach($file in 'NOTICE.txt','REBUILD.txt','build-static.sh','COPYING.RUNTIME','COPYING.MinGW-w64-runtime.txt'){
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
}
$credits=foreach($name in 'jfdctfst.c','jfdctint_template.c','jrevdct.c'){
    $lines=Get-Content -LiteralPath (Join-Path $src "libavcodec/$name") -TotalCount 37
    if($lines[-1] -notmatch 'assumed by the product vendor'){throw "Check IJG notice in $name"}
    "libavcodec/$name (unmodified FFmpeg release)"
    $lines
    " */"
    ""
}
$credits | Set-Content -LiteralPath (Join-Path $stage 'IJG-NOTICES.txt') -Encoding utf8NoBOM
$version | Set-Content -LiteralPath (Join-Path $stage 'BUILD.txt') -Encoding utf8NoBOM
$imports | Set-Content -LiteralPath (Join-Path $stage 'WINDOWS-IMPORTS.txt') -Encoding utf8NoBOM
$lines=foreach($f in Get-ChildItem -LiteralPath $stage -File | Sort-Object Name){
    (Get-FileHash -LiteralPath $f.FullName).Hash.ToLowerInvariant()+'  '+$f.Name
}
[IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS'),($lines -join "`n")+"`n")
$path=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $path))
$temp=$stage+'.zip'
$zip=[IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($f in Get-ChildItem -LiteralPath $stage -File | Sort-Object Name){
        $level=if($f.Extension -eq '.xz'){[IO.Compression.CompressionLevel]::NoCompression}else{[IO.Compression.CompressionLevel]::Optimal}
        $entry=$zip.CreateEntry($f.Name,$level)
        $entry.LastWriteTime=[DateTimeOffset]::new(2026,11,20,0,0,0,[TimeSpan]::Zero)
        $output=$entry.Open()
        try {
            $inputFile=$f.OpenRead()
            try {$inputFile.CopyTo($output)} finally {$inputFile.Dispose()}
        } finally {$output.Dispose()}
    }
} finally {$zip.Dispose()}
[IO.File]::Move($temp,$path)
Get-FileHash -LiteralPath $cli,$path | Format-List Path,Hash
