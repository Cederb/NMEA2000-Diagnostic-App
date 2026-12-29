# App-local optional x64 libraries. No driver setup, registration, hardware access or DLL execution.
[CmdletBinding()]
param(
    [string]$AppDirectory = (Join-Path $PSScriptRoot '..\dist'),
    [string]$ClassicZip,
    [string]$FdZip,
    [ValidateSet('Both','Classic','FD')][string]$Family='Both'
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$folder=Join-Path $AppDirectory 'Waveshare'
function Install-VerifiedLibrary([string]$Name,[string]$Url,[string]$Hash,[string]$Archive) {
    $target=Join-Path $folder $Name
    if(Test-Path -LiteralPath $target) {
        if((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $Hash) {
            throw "A different $Name exists. No files replaced. Use a separate app directory."
        }
        Write-Output "Already verified $target"
        return
    }
    $temporary=$null
    try {
        if(!$Archive) {
            $temporary=[IO.Path]::GetTempFileName()
            Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $temporary -TimeoutSec 90
            $Archive=$temporary
        }
        $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
        try {
            $entries=@($zip.Entries | Where-Object { $_.FullName -eq "x64/$Name" -or $_.FullName.EndsWith("/x64/$Name") })
            if($entries.Count -ne 1 -or $entries[0].Length -gt 1MB) {throw "Unexpected SDK layout for $Name."}
            $bytes=[byte[]]::new($entries[0].Length)
            $inputStream=$entries[0].Open()
            try {
                $offset=0
                while($offset -lt $bytes.Length){
                    $count=$inputStream.Read($bytes,$offset,$bytes.Length-$offset)
                    if(!$count){throw "Incomplete DLL for $Name."}
                    $offset+=$count
                }
            } finally { $inputStream.Dispose() }
        } finally { $zip.Dispose() }
        $sha=[Security.Cryptography.SHA256]::Create()
        try { $actual=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') }
        finally { $sha.Dispose() }
        if($actual -ne $Hash) {throw "Unexpected x64 DLL hash for $Name. Check SDK version. No unverified binary installed."}
        [void][IO.Directory]::CreateDirectory($folder)
        $file=[IO.File]::Open($target,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try { $file.Write($bytes,0,$bytes.Length) }
        finally { $file.Dispose() }
        Write-Output "Verified and installed $target"
    } finally { if($temporary){Remove-Item -LiteralPath $temporary} }
}
if($Family -ne 'FD') {
    Install-VerifiedLibrary 'ControlCAN.dll' 'https://files.waveshare.com/wiki/USB-CAN-B/Demo/lib/Secondary-lib-dll.zip' 'EB34F679DDD8C0A71D902647E3982AC5DAB10B111B1EB8C2524B63F9C235FB65' $ClassicZip
}
if($Family -ne 'Classic') {
    Install-VerifiedLibrary 'ControlCANFD.dll' 'https://files.waveshare.com/wiki/USB-CAN-FD/Demo/USB-CAN-FD_%20Library.zip' '990276C7B922B6B40B16C264D198A2035DD5715309F40472760CBA8B64CFCF18' $FdZip
}
