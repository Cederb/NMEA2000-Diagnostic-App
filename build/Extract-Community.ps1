# Rebuild the bundled subset from an already downloaded, pinned source. No network calls.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourcePath)
$ErrorActionPreference = 'Stop'
$sha = '7EB15376B9DD85664E920DB5F9002C9EA2B9FA8E2EA4819F8F6E4790BBD04638'
if ((Get-FileHash -LiteralPath $SourcePath).Hash -ne $sha) { throw 'Review the source revision before extracting variants.' }
$path = Join-Path $PSScriptRoot '..\src\Catalog'
$base = Get-Content -Raw -LiteralPath (Join-Path $path 'canboat.json') | ConvertFrom-Json -AsHashtable
$fork = Get-Content -Raw -LiteralPath $SourcePath | ConvertFrom-Json -AsHashtable
$approved = @(
    'garminAutopilotKeepalive'
    'garminAutopilotSubProtocol555'
    'garminAutopilotMotorCurrent'
    'garminAutopilotMotorVoltage'
    'garminButtonInterfaceIdleBeacon'
    'garminDevicePresenceMasterAdvertiseBeacon'
    'garminDisplayVersionIdentityHandshake'
    'garminGhcConfigKeyValueEntry'
    'garminGhcConfigTableBeacon'
    'garminGhcNodeStatusReport'
    'garminGhcSelfStatusBeacon'
    'garminGnssPositionErrorAndDop'
    'garminGpsmapDataSyncRecordA'
    'garminGpsmapDataSyncRecordB'
    'garminGlmLightingControl'
    'garminAutopilotInt32Field'
    'garminAutopilotUint8Field'
    'garminAutopilotUint32Field'
    'garminAutopilotFloatFieldRecord'
    'garminAutopilotInt8FieldRecord'
    'garminAutopilotInt16FieldRecord'
    'garminAutopilotInt32FieldRecord'
    'garminAutopilotUint8FieldRecord'
    'garminAutopilotUint16FieldRecord'
    'garminAutopilotUint32FieldRecord'
    'garminAutopilotFloatFieldRecordNoValue'
    'garminAutopilotInt8FieldRecordNoValue'
    'garminAutopilotInt32FieldRecordNoValue'
    'garminAutopilotUint8FieldRecordNoValue'
    'garminAutopilotUint16FieldRecordNoValue'
    'garminAutopilotUntypedFieldRecordNoValue'
    'garminAutopilotUntypedFieldRecord'
    'garminAutopilotFlaggedUint8Field'
    'garminAutopilotFloatFieldRecordTriple'
    'garminAutopilotUint8FieldRecordTriple'
    'garminAutopilotUint8FieldRecordList9'
    'garminAutopilotUint16FieldRecordList4'
    'garminAhrsAttMessage1'
    'garminAhrsAttMessage25'
    'garminAhrsAttMessage27'
    'garminAhrsAttMessage29'
    'garminSubProtocol1502Value'
    'mercuryAlarm'
    'mercuryVesselConfiguration'
    'fusionWifiState'
    'fusionInterfaceIpSetting'
    'fusionDhcpServerConfig'
    'fusionInterfaceState'
    'fusionNetworkType'
    'fusionLcdBrightness'
    'fusionIpSetting'
    'fusionPartNumber'
    'fusionServerInfo'
    'mercuryPopUpNotification'
    'navicoAlert'
    'mercurySmartCraftCalibrationTrimReply'
    'mercurySmartCraftCalibrationTrimTabReply'
    'mercurySmartCraftCalibrationTankReply'
    'mercurySmartCraftFuelUsedReset'
    'mercurySmartCraftFuelUsedSubtract'
    'mercurySingleLeverMode'
)
$variants = @($fork.PGNs | Where-Object { $_.Id -cin $approved })
if ($variants.Count -ne 61 -or @($approved | Where-Object { $_ -cnotin $variants.Id }).Count) {
    throw 'Unexpected selection.'
}
# Use private lookup names when the fork differs. Omit disputed labels entirely.
$tables = @()
foreach ($table in $fork.LookupEnumerations) {
    $fields = @($variants.Fields | Where-Object { $_.LookupEnumeration -eq $table.Name })
    if (!$fields.Count) { continue }
    $original = $base.LookupEnumerations | Where-Object { $_.Name -eq $table.Name }
    $values = @($table.EnumValues | Where-Object {
        $value = $_
        !($original.EnumValues | Where-Object { $_.Value -eq $value.Value -and $_.Name -cne $value.Name })
    })
    if ($original -and $values.Count -eq $table.EnumValues.Count -and
        !($values | Where-Object { $_.Value -notin $original.EnumValues.Value })) { continue }
    $name = 'COMMUNITY_' + $table.Name
    foreach ($field in $fields) { $field.LookupEnumeration = $name }
    $tables += [ordered]@{ Name=$name; EnumValues=$values }
}
$subset = [ordered]@{
    Source='https://raw.githubusercontent.com/pete-jorgensen/canboat/Decode-In-Progress-HyperActiveJ/docs/canboat.json'
    SHA256=$sha
    Version=$fork.Version
    Copyright=$fork.Copyright
    License=$fork.License
    Modifications='Selected 61 experimental variants. Scoped lookup tables and omitted conflicting labels. No changes to the upstream base catalog.'
    LookupEnumerations=$tables
    PGNs=$variants
}
$subset | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $path 'community.json') -Encoding utf8NoBOM
