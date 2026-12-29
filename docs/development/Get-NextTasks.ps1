# Read-only planner. No repository writes, launches, or hardware access.
[CmdletBinding()]
param(
    [ValidateRange(1,64)][int]$Workers = 3,
    [switch]$Forecast,
    [string]$Through,
    [string]$Board
)

$ErrorActionPreference = 'Stop'
if (!$Board) { $Board = Join-Path $PSScriptRoot 'board.md' }
$root = Split-Path -Parent (Resolve-Path -LiteralPath $Board).Path
$tasks = [ordered]@{}
$lines = Get-Content -LiteralPath $Board -Encoding UTF8
foreach ($line in $lines) {
    if ($line -notmatch '^\|' -or $line -match '^\| (ID |---)') { continue }
    $parts = @($line.Trim().Trim('|').Split('|') | ForEach-Object { $_.Trim() })
    if ($parts.Count -ne 8) { throw "Expected eight columns in $line" }
    $id,$target,$state,$role,$size,$needs,$area,$link = $parts
    if ($id -cnotmatch '^[A-Z][A-Z0-9]{2}$' -or $tasks.Contains($id)) { throw "Bad or duplicate ID $id" }
    if ($state -cnotin 'todo','active','done','blocked' -or $role -cnotin 'Lead','Worker','Manual' -or
        $size -cnotin 'S','M','L' -or $area -cnotmatch '^[A-Za-z0-9]+(/[A-Za-z0-9]+)*$') { throw "Invalid state, role, size or area on $id" }
    if ($link -notmatch '^\[([^\]]+)\]\(([a-z]+\.md)#([a-z0-9]+)\)$') { throw "Bad assignment link on $id" }
    $assignment,$brief,$anchor = $Matches[1],$Matches[2],$Matches[3]
    $doc = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root $brief)
    if ($anchor -cne $id.ToLowerInvariant() -or [regex]::Matches($doc,"(?m)^### $id\r?$").Count -ne 1) {
        throw "Expected one heading for $id in $brief"
    }
    $deps = @(if ($needs -ne '-') { $needs -split ',\s*' })
    $tasks.Add($id,[pscustomobject]@{
        ID=$id
        Target=$target
        State=$state
        Role=$role
        Size=$size
        Needs=$deps
        Area=$area
        Assignment=$assignment
        Brief="$brief#$anchor"
    })
}
if (!$tasks.Count) { throw 'Empty board' }
$workersOwned = @()
foreach ($item in $tasks.Values) {
    foreach ($dep in $item.Needs) {
        if (!$tasks.Contains($dep)) { throw "Unknown dependency $dep on $($item.ID)" }
        if ($item.State -in 'active','done' -and $tasks[$dep].State -ne 'done') {
            throw "$($item.ID) is $($item.State) before $dep has been accepted"
        }
    }
    if ($item.Role -eq 'Worker') {
        foreach ($other in $workersOwned) {
            if (($item.Area + '/').StartsWith($other + '/', [StringComparison]::OrdinalIgnoreCase) -or
                ($other + '/').StartsWith($item.Area + '/', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Overlapping worker areas $other and $($item.Area)"
            }
        }
        $workersOwned += $item.Area
    }
}
# Validate the complete graph, including held and manual assignments.
$visited = @{}
while ($visited.Count -lt $tasks.Count) {
    $countBefore = $visited.Count
    foreach ($item in $tasks.Values) {
        if ($visited[$item.ID]) { continue }
        if (@($item.Needs | Where-Object { !$visited[$_] }).Count -eq 0) { $visited[$item.ID] = $true }
    }
    if ($visited.Count -eq $countBefore) {
        $stuck = @($tasks.Keys | Where-Object { !$visited[$_] })
        throw "Cyclic dependency affecting $($stuck -join ', ')"
    }
}
$active = @($tasks.Values | Where-Object { $_.State -eq 'active' -and $_.Role -ne 'Manual' })
$busyLead = @($active | Where-Object { $_.Role -eq 'Lead' }).Count
if ($busyLead -gt 1) { throw 'Multiple active lead assignments' }
$included = @{}
if ($Through) {
    if (!$tasks.Contains($Through)) { throw "Unknown target $Through" }
    $pending = New-Object System.Collections.Stack
    $pending.Push($Through)
    while ($pending.Count) {
        $key = $pending.Pop()
        if ($included[$key]) { continue }
        $included[$key] = $true
        foreach ($dep in $tasks[$key].Needs) { $pending.Push($dep) }
    }
}
$round = 1
do {
    $open = @{Lead=1-$busyLead; Worker=[Math]::Max(0,$Workers-($active.Count-$busyLead))}
    $batch = @()
    foreach ($item in $tasks.Values) {
        if ($Through -and !$included[$item.ID]) { continue }
        if ($item.State -ne 'todo' -or $item.Role -eq 'Manual' -or $open[$item.Role] -le 0) { continue }
        if (@($item.Needs | Where-Object { $tasks[$_].State -ne 'done' }).Count) { continue }
        $batch += $item
        $open[$item.Role]--
        $item | Select-Object @{Name='Round';Expression={$round}},ID,Target,Role,Size,Area,Assignment,Brief
    }
    if (!$Forecast) {
        if (!$batch.Count) { Write-Host 'No free assignments. Check active work, holds and manual reviews.' }
        break
    }
    if (!$batch.Count -and !$active.Count) { break }
    # Forecast assumes each already active or newly assigned task passes in one round.
    foreach ($item in ($active + $batch)) { $item.State = 'done' }
    $active = @()
    $busyLead = 0
    $round++
} while ($true)
if ($Forecast) {
    $remaining = @($tasks.Values | Where-Object { $_.State -ne 'done' -and (!$Through -or $included[$_.ID]) })
    if ($remaining.Count) { Write-Host "Held, manual or dependent tasks omitted: $($remaining.ID -join ', ')" }
}
