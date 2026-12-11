#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$RunRoot,[Parameter(Mandatory=$true)][string]$CandidateRoot)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$RunRoot=[IO.Path]::GetFullPath($RunRoot); $CandidateRoot=[IO.Path]::GetFullPath($CandidateRoot)
if(-not $RunRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $RunRoot) -or
    -not $CandidateRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase)){throw 'Paths must be task build directories; RunRoot must be new.'}
$identity=Get-Content -LiteralPath (Join-Path $CandidateRoot 'identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if($identity.sourceHead -ne '0cff2b52982be5b1163aa9a62fb01f03ce91e0d2'){throw 'Unexpected source identity.'}
$encoder=Join-Path $CandidateRoot 'libriichi.pyd'
if((Get-FileHash -LiteralPath $encoder -Algorithm SHA256).Hash.ToLowerInvariant() -ne $identity.encoderSha256){throw 'Encoder identity mismatch.'}
$null=New-Item -ItemType Directory -Path $RunRoot
. (Join-Path $PSScriptRoot 'stage-runtime.ps1')
$source='D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python'
$dest=Join-Path $RunRoot 'python'
$files=Copy-Ai1300Runtime $source $dest
Copy-Item -LiteralPath $encoder -Destination (Join-Path $dest 'libriichi.pyd') -Force
$encoderRow=@($files | Where-Object {$_.path -eq 'libriichi.pyd'})
if($encoderRow.Count -ne 1){throw 'Expected one encoder row.'}
$encoderRow[0].sha256=$identity.encoderSha256
$encoderRow[0].bytes=(Get-Item -LiteralPath $encoder).Length
[IO.File]::WriteAllText((Join-Path $RunRoot 'runtime-inputs.json'),(($files | ConvertTo-Json -Depth 4) + "`n"),(New-Object Text.UTF8Encoding($false)))
$env:LOCAL_AI1300_MODEL='D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx'
& (Join-Path $dest 'python.exe') -B (Join-Path $PSScriptRoot 'test_worker.py') *> (Join-Path $RunRoot 'worker-test.log')
$nativeExit=$LASTEXITCODE
Add-Content -LiteralPath (Join-Path $RunRoot 'worker-test.log') -Value "native_exit=$nativeExit encoder_sha256=$($identity.encoderSha256)" -Encoding UTF8
if($null -eq $nativeExit -or $nativeExit -ne 0){throw "Candidate worker test failed: $nativeExit"}
Write-Host "CANDIDATE_RUNTIME_PASS encoderSha256=$($identity.encoderSha256)"
