#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Repository,
    [Parameter(Mandatory=$true)][string]$RunRoot,
    [Parameter(Mandatory=$true)][string]$SampleRoot,
    [Parameter(Mandatory=$true)][string]$EncoderPath,
    [Parameter(Mandatory=$true)][string]$EncoderSourceRoot
)

$ErrorActionPreference = 'Stop'
$Repository = [IO.Path]::GetFullPath($Repository)
$RunRoot = [IO.Path]::GetFullPath($RunRoot)
$SampleRoot = [IO.Path]::GetFullPath($SampleRoot)
$scriptPath = Join-Path $Repository 'tools/unity/build-g2-local-lite-player.ps1'
if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) { throw 'BUILD_SCRIPT_MISSING' }
if (Test-Path -LiteralPath $RunRoot) { throw 'RUN_ROOT_EXISTS' }
if (Test-Path -LiteralPath $SampleRoot) { throw 'SAMPLE_ROOT_EXISTS' }
$null = New-Item -ItemType Directory -Path $SampleRoot

$argsText = '-NoProfile -ExecutionPolicy RemoteSigned -File "' + $scriptPath + '"' +
    ' -EncoderPath "' + $EncoderPath + '"' +
    ' -EncoderSourceRoot "' + $EncoderSourceRoot + '"' +
    ' -RunRoot "' + $RunRoot + '" -TimeoutSeconds 1500 -PackageOnly'
$runner = Start-Process -FilePath 'powershell.exe' -ArgumentList $argsText -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $SampleRoot 'build.stdout.log') `
    -RedirectStandardError (Join-Path $SampleRoot 'build.stderr.log')

$records = New-Object System.Collections.Generic.List[object]
$lastHeartbeat = [DateTimeOffset]::UtcNow
do {
    $all = @(Get-CimInstance Win32_Process)
    $owned = New-Object 'System.Collections.Generic.HashSet[int]'
    $null = $owned.Add([int]$runner.Id)
    do {
        $prior = $owned.Count
        foreach ($item in $all) {
            if ($owned.Contains([int]$item.ParentProcessId)) {
                $null = $owned.Add([int]$item.ProcessId)
            }
        }
    } while ($owned.Count -gt $prior)

    [long]$working = 0
    [long]$private = 0
    [long]$unityWorking = 0
    [long]$unityPrivate = 0
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($item in $all) {
        if (-not $owned.Contains([int]$item.ProcessId)) { continue }
        $working += [long]$item.WorkingSetSize
        $private += [long]$item.PrivatePageCount
        $names.Add($item.Name + ':' + $item.ProcessId)
        if ($item.Name -ieq 'Unity.exe') {
            $unityWorking += [long]$item.WorkingSetSize
            $unityPrivate += [long]$item.PrivatePageCount
        }
    }
    $os = Get-CimInstance Win32_OperatingSystem
    $stage = 'STARTING'
    $runnerLog = Join-Path $RunRoot 'logs/runner.log'
    if (Test-Path -LiteralPath $runnerLog) {
        $last = Get-Content -LiteralPath $runnerLog -Tail 1 -ErrorAction SilentlyContinue
        if ($last) { $stage = [string]$last }
    }
    $records.Add([pscustomobject]@{
        utc = [DateTimeOffset]::UtcNow.ToString('o')
        stage = $stage
        processCount = $names.Count
        processNames = ($names -join ';')
        workingSetMiB = [math]::Round($working / 1MB, 1)
        privateCommitMiB = [math]::Round($private / 1MB, 1)
        unityWorkingSetMiB = [math]::Round($unityWorking / 1MB, 1)
        unityPrivateCommitMiB = [math]::Round($unityPrivate / 1MB, 1)
        freePhysicalMiB = [math]::Round(([long]$os.FreePhysicalMemory * 1KB) / 1MB, 1)
        freeCommitMiB = [math]::Round(([long]$os.FreeVirtualMemory * 1KB) / 1MB, 1)
    })
    if (([DateTimeOffset]::UtcNow - $lastHeartbeat).TotalSeconds -ge 30) {
        $latest = $records[$records.Count - 1]
        Write-Host ("MEMORY_HEARTBEAT samples={0} stage={1} workingSetMiB={2} freePhysicalMiB={3}" -f `
            $records.Count, $latest.stage, $latest.workingSetMiB, $latest.freePhysicalMiB)
        $lastHeartbeat = [DateTimeOffset]::UtcNow
    }
    Start-Sleep -Seconds 2
    $runner.Refresh()
} while (-not $runner.HasExited)
$runner.WaitForExit()
$runner.Refresh()
$runSummaryPath = Join-Path $RunRoot 'summary.json'
$nativeExit = if (Test-Path -LiteralPath $runSummaryPath) {
    [int](Get-Content -LiteralPath $runSummaryPath -Raw -Encoding UTF8 | ConvertFrom-Json).nativeExit
} else { 1 }
$records | Export-Csv -LiteralPath (Join-Path $SampleRoot 'samples.csv') -NoTypeInformation -Encoding UTF8
$peakWorking = ($records | Measure-Object workingSetMiB -Maximum).Maximum
$peakPrivate = ($records | Measure-Object privateCommitMiB -Maximum).Maximum
$peakUnityWorking = ($records | Measure-Object unityWorkingSetMiB -Maximum).Maximum
$minFreePhysical = ($records | Measure-Object freePhysicalMiB -Minimum).Minimum
$summary = [ordered]@{
    runnerExit = $nativeExit
    sampleCount = $records.Count
    sampleIntervalSeconds = 2
    peakProcessTreeWorkingSetMiB = $peakWorking
    peakProcessTreePrivateCommitMiB = $peakPrivate
    peakUnityWorkingSetMiB = $peakUnityWorking
    minimumSystemFreePhysicalMiB = $minFreePhysical
    firstSample = $records[0]
    lastSample = $records[$records.Count - 1]
    scope = 'Package-only runner and descendants observed by Win32_Process; reused build servers and shared pages may be outside/overcounted.'
}
[IO.File]::WriteAllText((Join-Path $SampleRoot 'summary.json'), ($summary | ConvertTo-Json -Depth 5),
    (New-Object Text.UTF8Encoding($false)))
Write-Host ("MEMORY_RESULT exit={0} peakTreeWorkingMiB={1} peakTreePrivateMiB={2} peakUnityWorkingMiB={3} minFreePhysicalMiB={4} samples={5}" -f `
    $nativeExit, $peakWorking, $peakPrivate, $peakUnityWorking, $minFreePhysical, $records.Count)
exit $nativeExit
