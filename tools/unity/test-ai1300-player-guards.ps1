#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$EvidenceRoot,[Parameter(Mandatory=$true)][string]$DataRoot,[Parameter(Mandatory=$true)][string]$PlayerDirectory)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot);$DataRoot=[IO.Path]::GetFullPath($DataRoot)
if(-not $EvidenceRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or
   -not $DataRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or
   (Test-Path -LiteralPath $EvidenceRoot) -or (Test-Path -LiteralPath $DataRoot)){throw 'EvidenceRoot and DataRoot must be new under build.'}
$null=New-Item -ItemType Directory -Path $EvidenceRoot
$player=Join-Path $EvidenceRoot 'fake-player'
. (Join-Path $PSScriptRoot 'ai1300-probe-fixture.ps1')
Copy-Ai1300ProbeFixture ([IO.Path]::GetFullPath($PlayerDirectory)) $player
[IO.File]::WriteAllText((Join-Path $player 'Mahjong.exe'),'not an executable')
$runner=Join-Path $PSScriptRoot 'run-ai1300-player-probe.ps1';$result=Join-Path $EvidenceRoot 'fake-run'
$ErrorActionPreference='Continue'
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -PlayerDirectory $player -EvidenceRoot $result -DataRoot $DataRoot -TimeoutSeconds 10 *> (Join-Path $EvidenceRoot 'fake-player.log')
$nativeExit=$LASTEXITCODE
$ErrorActionPreference='Stop'
if($nativeExit -eq 0 -or (Test-Path -LiteralPath (Join-Path $result 'result.json'))){throw 'Invalid Player was treated as successful.'}
$summary=Get-Content -LiteralPath (Join-Path $result 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if($summary.status -ne 'FAIL' -or $summary.stage -ne 'PLAYER'){throw 'Invalid Player failure was not sealed in the correct stage.'}
[IO.File]::WriteAllText((Join-Path $EvidenceRoot 'result.txt'),"fake_player_exit=$nativeExit`nstage=$($summary.stage)`nresult=PASS`n")
Write-Host 'Invalid Player correctly failed and was sealed.'
