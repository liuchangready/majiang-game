param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][int]$First,
    [Parameter(Mandatory)][ValidateRange(1,1024)][int]$Groups,
    [switch]$Profiles,
    [switch]$Focus
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$modes = 'suit','dragons','winds','orphans','same','mixed'
if ($Focus) { $Profiles = $true; $modes = 'winds','orphans' }
$budgets = if ($Profiles) { 0.0,0.2,0.2,1.5 } else { 0.0,0.05,0.2 }
$policies = if ($Profiles) { 'Uniform','Uniform','ByTarget','ByTarget' } else { 'Uniform','Uniform','Uniform' }
if (@(Get-ChildItem -LiteralPath $Path -File -Filter '*.json').Count -ne $modes.Count * $Groups) {
    throw 'Incomplete or unexpected result set'
}
$rows = foreach ($id in $First..($First+$Groups-1)) {
    foreach ($mode in $modes) {
        $file = Join-Path $Path "$id-$mode.json"
        $pair = Get-Content -Raw -LiteralPath $file -Encoding utf8 | ConvertFrom-Json
        $seats = @(0..3 | Where-Object { $null -ne $pair.goals[$_] })
        $expectedSeats = if ($mode -in 'same','mixed') { 2 } else { 1 }
        if ($pair.group -ne $id -or $pair.mode -ne $mode -or $pair.legs.Count -ne $budgets.Count -or
            $pair.dealer -ne [Math]::Floor($id / 4) % 4 -or $seats.Count -ne $expectedSeats -or
            $seats -notcontains ($id % 4)) { throw "Bad plan $file" }
        if (($mode -eq 'winds' -and $pair.goals[$id % 4] -ne 'Daisuushii') -or
            ($mode -eq 'orphans' -and $pair.goals[$id % 4] -ne 'Kokushi')) { throw "Unexpected goal in $file" }
        if ($expectedSeats -eq 2 -and (($pair.goals[$seats[0]] -eq $pair.goals[$seats[1]]) -ne ($mode -eq 'same'))) {
            throw "Bad target rotation $file"
        }
        for ($i = 0; $i -lt $budgets.Count; $i++) {
            $leg = $pair.legs[$i]
            if ($Profiles -and $leg.Strategy -ne $policies[$i]) { throw "Unexpected strategy in $file" }
            $win = [int]($seats -contains $leg.Winner)
            $n = $leg.DiscardChanges + $leg.ResponseChanges
            if ($leg.Budget -ne $budgets[$i] -or $leg.Points.Count -ne 4 -or $leg.Calls -lt 1 -or
                $leg.Ending -notin 'Ron','Tsumo','ExhaustiveDraw' -or ($leg.TargetWin -and !$win) -or
                ($i -eq 0 -and $n -ne 0) -or ($n -eq 0 -and $leg.Loss -ne 0) -or
                ($n -gt 0 -and $leg.Loss -ge $n * $leg.Budget)) { throw "Bad leg $i in $file" }
            $points = 0
            foreach ($seat in $seats) { $points += $leg.Points[$seat] }
            [pscustomobject]@{
                Id=$id; Mode=$mode; Arm=$i; B=$leg.Budget; Seats=$seats.Count; Wins=$win
                Hits=[int]$leg.TargetWin; Points=$points; Lost=[int]($seats -contains $leg.Loser)
                Draws=[int]($leg.Ending -eq 'ExhaustiveDraw'); Cuts=$leg.DiscardChanges
                Claims=$leg.ResponseChanges; Changed=[int]($n -gt 0); Calls=$leg.Calls
                Scored=$leg.Scored; AuthorityRon=$leg.AuthorityRon; Furiten=$leg.FuritenRemoved
                Infeasible=if ($Profiles) { $leg.Infeasible } else { 0 }
                TooFar=if ($Profiles) { $leg.TooFar } else { 0 }
                Late=if ($Profiles) { $leg.Late } else { 0 }
                ShantenProtected=if ($Profiles) { $leg.ShantenProtected } else { 0 }
                BudgetExceeded=if ($Profiles) { $leg.BudgetExceeded } else { 0 }
                NetChanged=[int](($leg.Points -join ',') -ne ($pair.legs[0].Points -join ','))
            }
        }
    }
}

function Get-ColumnSum($items, $field) {
    ($items | Measure-Object -Property $field -Sum).Sum
}
function Get-PairedHalfWidth($diff) {
    if ($diff.Count -lt 2) { return $null }
    $average = ($diff | Measure-Object -Average).Average
    $squared = 0.0
    foreach ($value in $diff) { $squared += ($value - $average) * ($value - $average) }
    if ($squared -eq 0) { return $null }
    [Math]::Round(1.96 * [Math]::Sqrt($squared / ($diff.Count * ($diff.Count - 1))), 3)
}

# Resample unit for comparisons is the whole underlying wall. Each pair
# has the same number of participant seats across all budget settings.
$scopes = if ($Focus) { $modes + @('all') } else { $modes + @('single','double','all') }
foreach ($scope in $scopes) {
    $set = switch ($scope) {
        'single' { $modes[0..3] }
        'double' { $modes[4..5] }
        'all' { $modes }
        default { $scope }
    }
    $selected = @($rows | Where-Object { $_.Mode -in $set })
    $blocks = @($selected | Group-Object Id)
    for ($i = 0; $i -lt $budgets.Count; $i++) {
        $arm = @($selected | Where-Object Arm -eq $i)
        $total = Get-ColumnSum $arm Seats
        $summary = [ordered]@{Scope=$scope; Strategy=$policies[$i]; B=$budgets[$i]; Rounds=$arm.Count; Seats=$total}
        foreach ($name in 'Wins','Hits','Lost','Draws','Points','Changed','Cuts','Claims','NetChanged','Scored','Calls','AuthorityRon','Furiten') {
            $summary[$name] = Get-ColumnSum $arm $name
        }
        if ($Profiles) {
            foreach ($name in 'Infeasible','TooFar','Late','ShantenProtected','BudgetExceeded') {
                $summary[$name] = Get-ColumnSum $arm $name
            }
        }
        foreach ($metric in 'Wins','Hits','Points') {
            $scale = if ($metric -eq 'Points') { 1.0 } else { 100.0 }
            $summary[$metric+'Mean'] = [Math]::Round($summary[$metric] * $scale / $total, 3)
            $diff = @(foreach ($block in $blocks) {
                $sum = 0.0
                foreach ($row in $block.Group) {
                    if ($row.Arm -eq $i) { $sum += $row.$metric }
                    if ($row.Arm -eq 0) { $sum -= $row.$metric }
                }
                $sum * $scale * $Groups / $total
            })
            $summary[$metric+'Diff'] = [Math]::Round(($diff | Measure-Object -Average).Average, 3)
            $summary[$metric+'Half95'] = Get-PairedHalfWidth $diff
        }
        [pscustomobject]$summary
    }
}
