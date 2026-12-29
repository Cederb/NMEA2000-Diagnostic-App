[CmdletBinding()]
param(
    [string]$Path=(Join-Path $PSScriptRoot '..\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe'),
    [string]$Destination=(Join-Path $PSScriptRoot '..\dist\Marine-Diagnostics-Preview-72-win-x64.zip'),
    [string]$Samples=(Join-Path $PSScriptRoot '..\dist\Boat-investigation')
)
$ErrorActionPreference='Stop'
# Explicit allowlist. Do not copy a working folder or user configuration.
$parts=[ordered]@{'Start here.txt'=(Join-Path $PSScriptRoot '..\docs\Preview72-Start.txt')}
$parts[(Split-Path -Leaf $Path)]=$Path
foreach($file in 'Healthy.marine','Healthy.marine.index.json','Healthy.marine.media','Healthy.baseline.json',
                'Incident.marine','Incident.marine.index.json','Incident.marine.media') {
    $parts["Boat-investigation/$file"]=Join-Path $Samples $file
}
$hashes=@{}
foreach($pair in $parts.GetEnumerator()){
    $inputFile=Get-Item -LiteralPath $pair.Value
    if($inputFile.PSIsContainer -or ($inputFile.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'Use ordinary files only.'
    }
    $hashes[$pair.Key]=(Get-FileHash -LiteralPath $inputFile.FullName -Algorithm SHA256).Hash
}
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$output=[IO.Compression.ZipFile]::Open($target,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($part in $parts.GetEnumerator()){
        $source=(Resolve-Path -LiteralPath $part.Value).Path
        $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($output,$source,$part.Key,[IO.Compression.CompressionLevel]::Fastest)
    }
} finally {$output.Dispose()}
$archive=[IO.Compression.ZipFile]::OpenRead($target)
try {
    if($archive.Entries.Count -ne $parts.Count){throw 'Unexpected file count.'}
    foreach($entry in $archive.Entries) {
        $stream=$entry.Open()
        try {
            if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne $hashes[$entry.FullName]){
                throw "Packaged content differs for $($entry.FullName)"
            }
        }finally{$stream.Dispose()}
    }
    Write-Output "PASS $($parts.Count) verified workshop files"
} finally {$archive.Dispose()}
Get-FileHash -LiteralPath $target -Algorithm SHA256
