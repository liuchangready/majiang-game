#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$root = [IO.Path]::GetFullPath($EvidenceRoot)
$build = [IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
if (-not $root.StartsWith($build, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $root)) { throw 'Evidence root must be new and inside build.' }
$null = New-Item -ItemType Directory -Path $root
. (Join-Path $PSScriptRoot 'stage-runtime.ps1')
$source = 'D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python'
$dest = Join-Path $root 'python'
$encoder = Join-Path $repo 'build/r5e4a91/libriichi.pyd'
$files = Copy-Ai1300Runtime $source $dest $encoder
if ((Test-Path -LiteralPath (Join-Path $dest 'mortal_ini')) -or
    (Test-Path -LiteralPath (Join-Path $dest 'mortal_ini-4.2.0.dist-info'))) { throw 'Unrelated experimental component was staged.' }
$duplicateRejected = $false
try { $null = Copy-Ai1300Runtime $source $dest } catch { $duplicateRejected = $true }
if (-not $duplicateRejected) { throw 'Existing runtime destination was accepted.' }
$missingRejected = $false
$missingDest = Join-Path $root 'missing-source-output'
try { $null = Copy-Ai1300Runtime (Join-Path $root 'missing-source') $missingDest } catch { $missingRejected = $true }
if (-not $missingRejected -or (Test-Path -LiteralPath $missingDest)) { throw 'Missing runtime source was not rejected before copying.' }
[IO.File]::WriteAllText((Join-Path $root 'runtime-inputs.json'), (($files | ConvertTo-Json -Depth 4) + "`n"), (New-Object Text.UTF8Encoding($false)))
$env:LOCAL_AI1300_MODEL = 'D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx'
& (Join-Path $dest 'python.exe') -B (Join-Path $PSScriptRoot 'test_worker.py') *> (Join-Path $root 'worker-test.log')
$nativeExit = $LASTEXITCODE
Add-Content -LiteralPath (Join-Path $root 'worker-test.log') -Encoding UTF8 -Value "native_exit=$nativeExit files=$($files.Count) duplicate_rejected=$duplicateRejected missing_rejected=$missingRejected"
if ($null -eq $nativeExit -or $nativeExit -ne 0) { throw "Staged runtime worker test failed: $nativeExit" }
Write-Output "Staged runtime worker test passed, files=$($files.Count)."
