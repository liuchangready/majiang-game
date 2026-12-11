#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$EvidenceRoot)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot)
if(-not $EvidenceRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $EvidenceRoot)){throw 'EvidenceRoot must be new under build.'}
$null=New-Item -ItemType Directory -Path $EvidenceRoot
. (Join-Path $PSScriptRoot 'stage-runtime.ps1')
$root=Join-Path $EvidenceRoot 'ai';$null=New-Item -ItemType Directory -Path $root
$source='D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python'
$null=Copy-Ai1300Runtime $source (Join-Path $root 'python') (Join-Path $repo 'build/r5e4a91/libriichi.pyd')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'worker.py') -Destination (Join-Path $root 'worker.py')
Copy-Item -LiteralPath 'D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx' -Destination (Join-Path $root 'model.onnx')
$diagnostic=Join-Path $PSScriptRoot 'diagnose-runtime.ps1'
$ErrorActionPreference='Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $diagnostic -AiRoot $root *> (Join-Path $EvidenceRoot 'positive.log')
$positiveExit=$LASTEXITCODE
$ErrorActionPreference='Stop'
if($positiveExit -ne 0 -or -not (Select-String -LiteralPath (Join-Path $EvidenceRoot 'positive.log') -Pattern 'DEPENDENCIES_OK' -Quiet)){throw 'Positive diagnostic failed.'}
$bad=Join-Path $EvidenceRoot 'bad';$null=New-Item -ItemType Directory -Path (Join-Path $bad 'python') -Force
Copy-Item -LiteralPath (Join-Path $root 'python/python.exe') -Destination (Join-Path $bad 'python/python.exe')
Copy-Item -LiteralPath (Join-Path $root 'worker.py') -Destination (Join-Path $bad 'worker.py')
Copy-Item -LiteralPath (Join-Path $root 'model.onnx') -Destination (Join-Path $bad 'model.onnx')
[IO.File]::WriteAllText((Join-Path $bad 'python/libriichi.pyd'),'invalid encoder')
$ErrorActionPreference='Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $diagnostic -AiRoot $bad *> (Join-Path $EvidenceRoot 'negative.log')
$negativeExit=$LASTEXITCODE
$ErrorActionPreference='Stop'
if($negativeExit -eq 0 -or -not (Select-String -LiteralPath (Join-Path $EvidenceRoot 'negative.log') -Pattern 'ENCODER_IDENTITY' -Quiet)){throw 'Invalid encoder diagnostic did not fail closed.'}
[IO.File]::WriteAllText((Join-Path $EvidenceRoot 'result.txt'),"positive_exit=$positiveExit`nnegative_exit=$negativeExit`nresult=PASS`n")
Write-Host 'Runtime diagnostic positive and invalid-encoder negative passed.'
