#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$EvidenceRoot,[Parameter(Mandatory=$true)][string]$ModelPath)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$buildRoot = [IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$EvidenceRoot = [IO.Path]::GetFullPath($EvidenceRoot)
if (-not $EvidenceRoot.StartsWith($buildRoot, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $EvidenceRoot)) { throw 'Evidence root must be a new directory under this worktree build/.' }
$null = New-Item -ItemType Directory -Path $EvidenceRoot
$runner = Join-Path $repo 'tools/unity/build-g2-local-lite-player.ps1'
$badModel = Join-Path $EvidenceRoot 'invalid-model.bin'
[IO.File]::WriteAllText($badModel, 'invalid model')
$badRoot = Join-Path $EvidenceRoot 'invalid-model-output'
$ErrorActionPreference = 'Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -ModelPath $badModel -RunRoot $badRoot *> (Join-Path $EvidenceRoot 'invalid-model.log')
$badExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($badExit -eq 0 -or (Test-Path -LiteralPath $badRoot)) { throw 'Invalid model did not fail before creating output.' }
# The removed worker switches must reject legacy encoder/source inputs before any build.
$encoderRoot = Join-Path $EvidenceRoot 'invalid-encoder-output'
$ErrorActionPreference = 'Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -EncoderPath $badModel -RunRoot $encoderRoot *> (Join-Path $EvidenceRoot 'invalid-encoder.log')
$encoderExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($encoderExit -eq 0 -or (Test-Path -LiteralPath $encoderRoot)) { throw 'Invalid encoder did not fail before creating output.' }
$badSource = Join-Path $EvidenceRoot 'invalid-source'
$null = New-Item -ItemType Directory -Path $badSource
[IO.File]::WriteAllText((Join-Path $badSource 'encoder-source.zip'), 'invalid source')
[IO.File]::WriteAllText((Join-Path $badSource 'encoder-source.sha256'), ('0' * 64))
$sourceRoot = Join-Path $EvidenceRoot 'invalid-source-output'
$ErrorActionPreference = 'Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -EncoderSourceRoot $badSource -RunRoot $sourceRoot *> (Join-Path $EvidenceRoot 'invalid-source.log')
$sourceExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($sourceExit -eq 0 -or (Test-Path -LiteralPath $sourceRoot)) { throw 'Invalid encoder source did not fail before creating output.' }
$mutex = New-Object System.Threading.Mutex($false, 'Local\MahjongV5P45UnityValidation')
$held = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw 'Shared Unity mutex already in use; lock negative test not run.' }
    $lockRoot = Join-Path $EvidenceRoot 'lock-timeout-output'
    $ErrorActionPreference = 'Continue'
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -ModelPath $ModelPath -RunRoot $lockRoot -MutexTimeoutSeconds 1 -MutexHeartbeatSeconds 1 *> (Join-Path $EvidenceRoot 'lock-timeout.log')
    $lockExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $lockSummary = Get-Content -LiteralPath (Join-Path $lockRoot 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($lockExit -eq 0 -or $lockSummary.stage -ne 'WAIT_MUTEX' -or $lockSummary.mutexHeld -ne $false) { throw 'Lock timeout was not reported correctly.' }
    $cancelFile = Join-Path $EvidenceRoot 'cancel.signal'
    [IO.File]::WriteAllText($cancelFile, 'cancel')
    $cancelRoot = Join-Path $EvidenceRoot 'cancel-output'
    $ErrorActionPreference = 'Continue'
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -ModelPath $ModelPath -RunRoot $cancelRoot -MutexTimeoutSeconds 2 -MutexCancelFile $cancelFile *> (Join-Path $EvidenceRoot 'cancel.log')
    $cancelExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $cancelSummary = Get-Content -LiteralPath (Join-Path $cancelRoot 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($cancelExit -eq 0 -or $cancelSummary.stage -ne 'WAIT_MUTEX' -or $cancelSummary.mutexHeld -ne $false) { throw 'Cancellation was not reported correctly.' }
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'result.txt'), "invalid_model_exit=$badExit`ninvalid_encoder_exit=$encoderExit`ninvalid_source_exit=$sourceExit`nlock_exit=$lockExit`ncancel_exit=$cancelExit`nresult=PASS`n")
} finally {
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
Write-Output 'Build guard negative tests passed.'
