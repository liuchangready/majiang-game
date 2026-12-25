#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$PlayerDirectory,
    [Parameter(Mandatory=$true)][string]$EvidenceRoot,
    [Parameter(Mandatory=$true)][string]$DataRoot,
    [int]$TimeoutSeconds = 150,
    [int]$MutexTimeoutSeconds = 600,
    [int]$HeartbeatSeconds = 30,
    [string]$MutexCancelFile
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$buildRoot = [IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$PlayerDirectory = [IO.Path]::GetFullPath($PlayerDirectory)
$EvidenceRoot = [IO.Path]::GetFullPath($EvidenceRoot)
$DataRoot = [IO.Path]::GetFullPath($DataRoot)
foreach ($path in @($PlayerDirectory,$EvidenceRoot,$DataRoot)) {
    if (-not $path.StartsWith($buildRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'All paths must be inside this worktree build directory.' }
}
if ((Test-Path -LiteralPath $EvidenceRoot) -or (Test-Path -LiteralPath $DataRoot)) { throw 'Evidence and data roots must be new.' }
$maxSavePath = Join-Path $DataRoot 'G2LocalLite/runs/20261120T000000000Z-00000000000000000000000000000000/local/local-lite-00000000000000000000000000000000.save.tmp.00000000000000000000000000000000'
if ($maxSavePath.Length -gt 240) { throw "DATAROOT_TOO_LONG_FOR_NATIVE_WINDOWS_SAVE_PATH:$($maxSavePath.Length)" }
if ($TimeoutSeconds -lt 1 -or $TimeoutSeconds -gt 600 -or $MutexTimeoutSeconds -lt 1 -or $MutexTimeoutSeconds -gt 600 -or $HeartbeatSeconds -lt 1 -or $HeartbeatSeconds -gt 30) { throw 'Invalid timeout or heartbeat.' }
$exe = Join-Path $PlayerDirectory 'Mahjong.exe'
$model = Join-Path $PlayerDirectory 'Mahjong_Data/StreamingAssets/LocalAi1300/model.onnx'
. (Join-Path $repo 'tools/local-ai1300/stage-csharp-runtime.ps1')
Assert-Ai1300CSharpPlayer $PlayerDirectory
$encoder = Join-Path $PlayerDirectory 'Mahjong_Data/Managed/Mahjong.Ai.dll'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf) -or -not (Test-Path -LiteralPath $model -PathType Leaf)) { throw 'Player or model missing.' }
$modelSha = (Get-FileHash -LiteralPath $model -Algorithm SHA256).Hash.ToLowerInvariant()
if ($modelSha -ne '9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0') { throw 'Packaged model identity mismatch.' }
if (-not (Test-Path -LiteralPath $encoder -PathType Leaf)) { throw 'Packaged encoder missing.' }
$encoderSha = (Get-FileHash -LiteralPath $encoder -Algorithm SHA256).Hash.ToLowerInvariant()
$runtimeInputs = Get-Content -LiteralPath (Join-Path (Split-Path $PlayerDirectory -Parent) 'runtime-inputs.json') -Raw | ConvertFrom-Json
if ($runtimeInputs.encoder -ne 'Local1300V4-CSharp' -or $encoderSha -ne $runtimeInputs.managed.'Mahjong.Ai.dll') { throw 'Packaged encoder identity mismatch.' }
$null = New-Item -ItemType Directory -Path $EvidenceRoot,$DataRoot
$runnerLog = Join-Path $EvidenceRoot 'runner.log'
$playerLog = Join-Path $EvidenceRoot 'player.log'
$mutex = New-Object System.Threading.Mutex($false, 'Local\MahjongV5P45UnityValidation')
$held = $false; $process = $null; $playerStarted = $false; $exitCode = 1; $stage = 'WAIT_MUTEX'; $started = [DateTimeOffset]::UtcNow
function Write-Stage([string]$message) {
    $line = '[' + [DateTimeOffset]::UtcNow.ToString('o') + '] ' + $message
    Write-Host $line; Add-Content -LiteralPath $runnerLog -Value $line -Encoding UTF8
}
try {
    $waitDeadline = [DateTimeOffset]::UtcNow.AddSeconds($MutexTimeoutSeconds)
    $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds($HeartbeatSeconds)
    while (-not $held -and [DateTimeOffset]::UtcNow -lt $waitDeadline) {
        if ($MutexCancelFile -and (Test-Path -LiteralPath $MutexCancelFile)) { throw 'CANCELLED_WHILE_WAITING' }
        try { $held = $mutex.WaitOne(1000) } catch [System.Threading.AbandonedMutexException] { $held = $true }
        if (-not $held -and [DateTimeOffset]::UtcNow -ge $nextHeartbeat) { Write-Stage 'HEARTBEAT stage=WAIT_MUTEX'; $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds($HeartbeatSeconds) }
    }
    if (-not $held) { throw 'SHARED_MUTEX_TIMEOUT' }
    $stage = 'PLAYER'
    $args = @('-smoke-data',('"'+$DataRoot+'"'),'-g2-local-lite-ai-smoke','-logFile',('"'+$playerLog+'"')) -join ' '
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe; $start.Arguments = $args; $start.WorkingDirectory = $PlayerDirectory
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $process = New-Object Diagnostics.Process; $process.StartInfo = $start
    if (-not $process.Start()) { throw 'PLAYER_START_FAILED' }
    $playerStarted = $true
    Write-Stage "PLAYER_STARTED pid=$($process.Id)"
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds); $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds($HeartbeatSeconds)
    while (-not $process.WaitForExit(1000) -and [DateTimeOffset]::UtcNow -lt $deadline) {
        if ($MutexCancelFile -and (Test-Path -LiteralPath $MutexCancelFile)) { throw 'CANCELLED' }
        if ([DateTimeOffset]::UtcNow -ge $nextHeartbeat) { Write-Stage "HEARTBEAT stage=PLAYER pid=$($process.Id)"; $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds($HeartbeatSeconds) }
    }
    if (-not $process.HasExited) { throw 'PLAYER_TIMEOUT' }
    $process.WaitForExit(); $nativeExit = $process.ExitCode
    $stage = 'VERIFY'
    if (-not (Test-Path -LiteralPath $playerLog -PathType Leaf)) { throw 'PLAYER_LOG_MISSING' }
    $lines = Get-Content -LiteralPath $playerLog -Encoding UTF8
    if ($nativeExit -ne 0 -or -not ($lines -match 'LOCAL_AI1300_PLAYER_PROBE_PASS')) { throw "PLAYER_PROBE_FAILED exit=$nativeExit" }
    $seats = @()
    foreach ($seat in 1..3) {
        $matching = @($lines | Where-Object { $_ -match "LOCAL_AI1300_PLAYER_PROBE seat=$seat calls=(\d+) applied=(\d+) fallbacks=(\d+) forced_selected=(\d+) forced_applied=(\d+) fallback_applied=(\d+)" })
        if ($matching.Count -ne 1) { throw "SEAT_EVIDENCE_MISSING_$seat" }
        $null = $matching[0] -match "LOCAL_AI1300_PLAYER_PROBE seat=$seat calls=(\d+) applied=(\d+) fallbacks=(\d+) forced_selected=(\d+) forced_applied=(\d+) fallback_applied=(\d+)"
        $calls = [int]$Matches[1]; $applied = [int]$Matches[2]; $fallbacks = [int]$Matches[3]
        $forcedSelected = [int]$Matches[4]; $forcedApplied = [int]$Matches[5]; $fallbackApplied = [int]$Matches[6]
        if ($calls -lt 1 -or $applied -lt 1) { throw "SEAT_MODEL_NOT_APPLIED_$seat" }
        if ($fallbacks -ne 0 -or $fallbackApplied -ne 0) { throw "SEAT_MODEL_FALLBACK_$seat" }
        $seats += [ordered]@{seat=$seat; calls=$calls; applied=$applied; fallbacks=$fallbacks; forcedSelected=$forcedSelected; forcedApplied=$forcedApplied; fallbackApplied=$fallbackApplied}
    }
    $timings = @($lines | ForEach-Object { if ($_ -match 'reason=ORDINARY_MODEL_INFERRED detail=(\d+) verified_model_sha256=([0-9a-f]{64}) verified_encoder_sha256=([0-9a-f]{64})') {
        if ($Matches[2] -ne $modelSha) { throw 'PLAYER_MODEL_HASH_MISMATCH' }
        if ($Matches[3] -ne $encoderSha) { throw 'PLAYER_ENCODER_HASH_MISMATCH' }; [long]$Matches[1]
    } })
    if ($timings.Count -eq 0) { throw 'NO_VERIFIED_MODEL_TIMINGS' }
    $callsTotal = ($seats | ForEach-Object { [long]$_['calls'] } | Measure-Object -Sum).Sum
    $result = [ordered]@{ status='PASS'; player=$exe; exeSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant();
        modelSha256=$modelSha; encoderSha256=$encoderSha; nativeExit=$nativeExit; seats=$seats; inferenceCalls=$callsTotal; inferenceDecisions=$timings.Count;
        latencyMinMs=($timings | Measure-Object -Minimum).Minimum; latencyMaxMs=($timings | Measure-Object -Maximum).Maximum;
        latencyMeanMs=($timings | Measure-Object -Average).Average; playerLog=$playerLog; dataRoot=$DataRoot }
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'result.json'), (($result | ConvertTo-Json -Depth 6) + "`n"), (New-Object Text.UTF8Encoding($false)))
    $exitCode = 0; $stage = 'COMPLETE'; Write-Stage 'PLAYER_MODEL_PROBE_PASS'
} catch { Write-Stage "FAILED stage=$stage type=$($_.Exception.GetType().Name) message=$($_.Exception.Message)" }
finally {
    if ($process -and $playerStarted -and -not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(10000)) { $process.Kill(); $null = $process.WaitForExit(10000) }
    }
    if ($process) { $process.Dispose() }
    if ($held) { $mutex.ReleaseMutex() }; $mutex.Dispose()
    $summary = [ordered]@{status=$(if ($exitCode -eq 0) {'PASS'} else {'FAIL'}); stage=$stage; nativeExit=$exitCode;
        startedUtc=$started.ToString('o'); endedUtc=[DateTimeOffset]::UtcNow.ToString('o'); mutexHeld=$held}
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'summary.json'), (($summary | ConvertTo-Json -Depth 4) + "`n"), (New-Object Text.UTF8Encoding($false)))
    $files = @(Get-ChildItem -LiteralPath $EvidenceRoot -File | Where-Object {$_.Name -notin @('manifest.json','manifest.sha256')} | Sort-Object Name | ForEach-Object {
        [ordered]@{path=$_.Name; bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
    })
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'manifest.json'), (([ordered]@{files=$files} | ConvertTo-Json -Depth 6) + "`n"), (New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'manifest.sha256'), ((Get-FileHash -LiteralPath (Join-Path $EvidenceRoot 'manifest.json') -Algorithm SHA256).Hash.ToLowerInvariant() + "`n"), (New-Object Text.UTF8Encoding($false)))
}
exit $exitCode
