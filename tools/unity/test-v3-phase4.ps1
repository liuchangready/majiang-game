#requires -Version 5.1
<#
.SYNOPSIS
    Reproducible verification runner for V3 Phase 4 (LocalHost + Unity EditMode/PlayMode + Windows Player).

.DESCRIPTION
    Windows PowerShell 5.1 compatible. Acquires the shared Unity mutex
    Local\MahjongV5P45UnityValidation with bounded waits and 30s heartbeats,
    avoids -nographics on PlayMode graphics tests, never passes -quit with
    -runTests, writes all logs/XML/screenshots under a new -RunRoot directory
    inside build/, and cleans known Unity test-runner side-effect noise
    without altering source assets or Table.unity.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$RunRoot,
    [string]$UnityPath = 'D:/Unity/Hub/Editor/6000.3.27f1/Editor/Unity.exe',
    [string]$DotnetPath = 'D:/Unity/dotnet/dotnet.exe',
    [string]$EditModeFilter = 'Mahjong.Unity.Tests.EditMode.V3TablePhase4EditModeTests;Mahjong.Unity.Tests.EditMode.V3TablePhase3EditModeTests;Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests;Mahjong.Unity.Tests.EditMode.V3TablePhase1EditModeTests;Mahjong.Unity.Tests.EditMode.AppCompositionTests;Mahjong.Unity.Tests.EditMode.BackNavigationTests;Mahjong.Unity.Tests.EditMode.ClientVisibleEventEditModeTests;Mahjong.Unity.Tests.EditMode.DesignViewportTests;Mahjong.Unity.Tests.EditMode.FontFallbackPolicyTests;Mahjong.Unity.Tests.EditMode.LocalHostCompositionTests;Mahjong.Unity.Tests.EditMode.LocalLiteFontFallbackTests;Mahjong.Unity.Tests.EditMode.MainThreadDispatcherTests;Mahjong.Unity.Tests.EditMode.PlatformPathTests;Mahjong.Unity.Tests.EditMode.PrivateLedgerAuthorizationTests;Mahjong.Unity.Tests.EditMode.SceneRoutingTests;Mahjong.Unity.Tests.EditMode.SettlementDisplayTests;Mahjong.Unity.Tests.EditMode.SpectatorWhitelistTests',
    [string]$PlayModeFilter = 'Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests;Mahjong.Unity.Tests.PlayMode.RuntimeCheatArmingPlayModeTests;Mahjong.Unity.Tests.PlayMode.TablePlayModeTests;Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests;Mahjong.Unity.Tests.PlayMode.C04PlayerActionScenarioTests;Mahjong.Unity.Tests.PlayMode.C04PlayerCheatScenarioTests;Mahjong.Unity.Tests.PlayMode.LocalHostCompositionPlayModeTests;Mahjong.Unity.Tests.PlayMode.BootNavigationPlayModeTests;Mahjong.Unity.Tests.PlayMode.BackButtonPlayModeTests;Mahjong.Unity.Tests.PlayMode.DisplaySafeAreaPlayModeTests',
    [string]$ModelPath = '',
    [string]$PythonRuntimePath = '',
    [string]$EncoderPath = '',
    [string]$EncoderSourceRoot = '',
    [string]$ExistingPlayerExe = '',
    [string]$SmokeDataRoot = '',
    [switch]$SkipBuildShared,
    [switch]$SkipDotnet,
    [switch]$SkipEditMode,
    [switch]$SkipPlayMode,
    [switch]$IncludePlayer,
    [switch]$IncludePhase5Player,
    [switch]$FullPlayerValidation,
    [switch]$RunWrapperSelfTests,
    [switch]$OpponentCallGraphicsMatrix,
    [switch]$ForceD3D11,
    [int]$MutexTimeoutSeconds = 600,
    [int]$HeartbeatSeconds = 30,
    [int]$UnityTimeoutSeconds = 1200,
    [int]$PlayerSmokeTimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$project = Join-Path $repo 'unity\Mahjong.Unity'
if (-not $RunRoot) {
    $RunRoot = Join-Path $repo ('build\phase4-val-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
if (-not [IO.Path]::IsPathRooted($RunRoot)) {
    $RunRoot = Join-Path $repo $RunRoot
}
$RunRoot = [IO.Path]::GetFullPath($RunRoot)
$buildBase = [IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
if (-not $RunRoot.StartsWith($buildBase, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'RunRoot must reside inside worktree build/.'
}
if ($IncludePlayer) {
    if (-not [string]::IsNullOrWhiteSpace($ExistingPlayerExe)) {
        if (-not [IO.Path]::IsPathRooted($ExistingPlayerExe)) { $ExistingPlayerExe = Join-Path $repo $ExistingPlayerExe }
        $ExistingPlayerExe = [IO.Path]::GetFullPath($ExistingPlayerExe)
        if (-not (Test-Path -LiteralPath $ExistingPlayerExe -PathType Leaf)) {
            throw "EXISTING_PLAYER_EXE_MISSING: $ExistingPlayerExe"
        }
    }
    else {
        if ([string]::IsNullOrWhiteSpace($ModelPath) -or
            [string]::IsNullOrWhiteSpace($PythonRuntimePath) -or
            [string]::IsNullOrWhiteSpace($EncoderPath) -or
            [string]::IsNullOrWhiteSpace($EncoderSourceRoot)) {
            throw 'MISSING_EXPLICIT_PLAYER_DEPS: -IncludePlayer requires explicit -ModelPath, -PythonRuntimePath, -EncoderPath, and -EncoderSourceRoot (or -ExistingPlayerExe).'
        }
    if (-not [IO.Path]::IsPathRooted($EncoderPath)) { $EncoderPath = Join-Path $repo $EncoderPath }
    if (-not [IO.Path]::IsPathRooted($EncoderSourceRoot)) { $EncoderSourceRoot = Join-Path $repo $EncoderSourceRoot }
    if (-not (Test-Path -LiteralPath $ModelPath -PathType Leaf)) { throw "MISSING_MODEL_PATH: $ModelPath" }
    if (-not (Test-Path -LiteralPath (Join-Path $PythonRuntimePath 'python.exe') -PathType Leaf)) { throw "MISSING_PYTHON_RUNTIME: $PythonRuntimePath" }
    if (-not (Test-Path -LiteralPath $EncoderPath -PathType Leaf)) { throw "MISSING_ENCODER_PATH: $EncoderPath" }
    if (-not (Test-Path -LiteralPath (Join-Path $EncoderSourceRoot 'encoder-source.zip') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $EncoderSourceRoot 'encoder-source.sha256') -PathType Leaf)) {
        throw "MISSING_ENCODER_SOURCE_ARCHIVE: $EncoderSourceRoot"
    }
    }
}
if (Test-Path -LiteralPath $RunRoot) {
    throw "RunRoot already exists (exclusive output required): $RunRoot"
}
New-Item -ItemType Directory -Force -Path $RunRoot | Out-Null
if ([string]::IsNullOrWhiteSpace($env:P44_SCREENSHOT_DIR)) { $env:P44_SCREENSHOT_DIR = Join-Path $RunRoot 'screenshots' }
if ([string]::IsNullOrWhiteSpace($env:V3_SCREENSHOT_DIR)) { $env:V3_SCREENSHOT_DIR = Join-Path $RunRoot 'screenshots' }
if ($OpponentCallGraphicsMatrix) {
    if ($SkipPlayMode) { throw 'OpponentCallGraphicsMatrix requires PlayMode.' }
    if ($SkipBuildShared) { throw 'OpponentCallGraphicsMatrix requires rebuilding shared plugins.' }
    if ($IncludePlayer -or $IncludePhase5Player) { throw 'Run Player validation separately from the graphics matrix.' }
    $env:V3_SCREENSHOT_DIR = Join-Path $RunRoot 'screenshots'
    $PlayModeFilter = (@('Chi','Pon','OpenKan','ClosedKan','AddedKan') | ForEach-Object {
        $kind = $_; 1..3 | ForEach-Object { 'Mahjong.Unity.Tests.PlayMode.C04PlayerCheatScenarioTests.Matrix' + $kind + $_ }
    }) -join ';'
}

$logs = Join-Path $RunRoot 'logs'
$xmlDir = Join-Path $RunRoot 'xml'
New-Item -ItemType Directory -Force -Path $logs, $xmlDir | Out-Null

function Validate-V3Phase4SmokeArtifact(
    [string]$ExpectedMode,
    [int]$ProcessExitCode,
    [string]$EvidenceDir) {
    if ($ProcessExitCode -eq 124) {
        return [pscustomobject]@{ ok = $false; reason = 'TIMEOUT_NOT_ALLOWED(exit=124)' }
    }
    $jsonPath = Join-Path $EvidenceDir 'v3-phase4-smoke-result.json'
    if (-not (Test-Path -LiteralPath $jsonPath -PathType Leaf)) {
        return [pscustomobject]@{ ok = $false; reason = 'MISSING_RESULT_JSON' }
    }
    try {
        $r = (Read-TextSmart $jsonPath) | ConvertFrom-Json
    }
    catch {
        return [pscustomobject]@{ ok = $false; reason = ('INVALID_RESULT_JSON: ' + $_.Exception.Message) }
    }
    if ($null -eq $r) {
        return [pscustomobject]@{ ok = $false; reason = 'EMPTY_RESULT_JSON' }
    }

    if ([string]::IsNullOrEmpty($ExpectedMode)) {
        if ($ProcessExitCode -ne 0) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_NON_ZERO_EXIT(exit=$ProcessExitCode)" }
        }
        if ($r.status -ne 'PASS' -or -not [string]::IsNullOrEmpty([string]$r.failure)) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_STATUS_NOT_PASS(status=$($r.status),failure=$($r.failure))" }
        }
        if (-not [string]::IsNullOrEmpty([string]$r.negativeProbeMode)) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_UNEXPECTED_NEG_MODE($($r.negativeProbeMode))" }
        }
        $requiredBoolGates = @(
            'realTileMarkSubmitted', 'realTileMarkReceiptApplied', 'realTileMarkRiverTracked',
            'realSleeveTriggerPointReached', 'realSleeveBloomOffered', 'realSleeveCardClicked', 'realSleeveReceiptApplied',
            'realSleeveCostVerified', 'realSleeveEntityVerified', 'realSleeveChoiceExactResultVerified',
            'realOppLeftBubbleShown', 'realOppTopBubbleShown', 'realOppRightBubbleShown',
            'realOppScreenHitsAndAntiPenetrationVerified', 'realOppDiscardAutoClosedBubble',
            'realBubbleUiLayoutClear', 'roundChangeBubbleCleanupVerified', 'returnedToMenu'
        )
        foreach ($g in $requiredBoolGates) {
            if ($r.$g -ne $true) {
                return [pscustomobject]@{ ok = $false; reason = "POSITIVE_GATE_FALSE($g)" }
            }
        }
        if ([int]$r.realTileMarkRiverTileId -lt 0 -or [int]$r.realTileMarkRiverIndex -lt 0) {
            return [pscustomobject]@{ ok = $false; reason = 'POSITIVE_RIVER_META_INVALID' }
        }
        if ([int]$r.realSleeveExpectedCost -ne 10 -or [int]$r.realSleeveActualCost -ne 10) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_COST_MISMATCH($($r.realSleeveActualCost)/$($r.realSleeveExpectedCost))" }
        }
        if ([int]$r.realSleeveExpectedEntityId -lt 0 -or [int]$r.realSleeveActualEntityId -ne [int]$r.realSleeveExpectedEntityId) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_ENTITY_MISMATCH($($r.realSleeveActualEntityId)/$($r.realSleeveExpectedEntityId))" }
        }
        if ([string]::IsNullOrWhiteSpace([string]$r.tileMarkRequestId) -or [string]::IsNullOrWhiteSpace([string]$r.sleeveRequestId)) {
            return [pscustomobject]@{ ok = $false; reason = 'POSITIVE_MISSING_REQUEST_IDS' }
        }
        $r1 = [string]$r.round1Id; $r2 = [string]$r.round2Id; $r3 = [string]$r.round3Id
        if ([string]::IsNullOrWhiteSpace($r1) -or [string]::IsNullOrWhiteSpace($r2) -or [string]::IsNullOrWhiteSpace($r3) -or
            $r1 -eq $r2 -or $r2 -eq $r3 -or $r1 -eq $r3) {
            return [pscustomobject]@{ ok = $false; reason = "POSITIVE_ROUNDS_NOT_DISTINCT($r1|$r2|$r3)" }
        }
        $expectedShots = @(
            '01-v3-real-tilemark-preselect.png',
            '02-v3-real-tilemark-confirmed-river.png',
            '03-v3-real-sleeve-offer.png',
            '04-v3-real-sleeve-resolved.png',
            '05-v3-real-opp-left-flipped-bubble.png',
            '06-v3-real-opp-top-flipped-bubble.png',
            '07-v3-real-opp-right-flipped-bubble.png',
            '08-v3-real-opp-right-discard-autoclose.png'
        )
        foreach ($shotName in $expectedShots) {
            $shotFile = Join-Path $EvidenceDir $shotName
            if (-not (Test-Path -LiteralPath $shotFile -PathType Leaf) -or (Get-Item -LiteralPath $shotFile).Length -le 0) {
                return [pscustomobject]@{ ok = $false; reason = "POSITIVE_MISSING_SCREENSHOT($shotName)" }
            }
        }
        if ($null -eq $r.screenshots -or @($r.screenshots).Count -lt $expectedShots.Count) {
            return [pscustomobject]@{ ok = $false; reason = 'POSITIVE_SCREENSHOT_LIST_INCOMPLETE' }
        }
        foreach ($sPath in @($r.screenshots)) {
            if ([string]::IsNullOrWhiteSpace([string]$sPath) -or
                -not (Test-Path -LiteralPath ([string]$sPath) -PathType Leaf) -or
                (Get-Item -LiteralPath ([string]$sPath)).Length -le 0) {
                return [pscustomobject]@{ ok = $false; reason = "POSITIVE_RECORDED_SCREENSHOT_MISSING($sPath)" }
            }
        }

        Add-Type -AssemblyName System.Drawing
        $allImages = New-Object 'System.Collections.Generic.List[string]'
        $seenImages = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($shotName in $expectedShots) {
            $full = [IO.Path]::GetFullPath((Join-Path $EvidenceDir $shotName))
            if ($seenImages.Add($full)) { $allImages.Add($full) | Out-Null }
        }
        foreach ($sPath in @($r.screenshots)) {
            $full = [IO.Path]::GetFullPath([string]$sPath)
            if ($seenImages.Add($full)) { $allImages.Add($full) | Out-Null }
        }
        foreach ($imgPath in $allImages) {
            $leaf = Split-Path -Leaf $imgPath
            $bmp = $null
            try {
                $bmp = New-Object System.Drawing.Bitmap($imgPath)
                if ($bmp.Width -lt 1280 -or $bmp.Height -lt 720) {
                    return [pscustomobject]@{ ok = $false; reason = "POSITIVE_SCREENSHOT_DIMENSIONS_TOO_SMALL($leaf`:$($bmp.Width)x$($bmp.Height))" }
                }
                $colors = New-Object 'System.Collections.Generic.HashSet[int]'
                $nonBlack = 0
                for ($y = 0; $y -lt $bmp.Height; $y += 16) {
                    for ($x = 0; $x -lt $bmp.Width; $x += 16) {
                        $px = $bmp.GetPixel($x, $y)
                        [void]$colors.Add(($px.ToArgb() -band 0x00FFFFFF))
                        if (([int]$px.R + [int]$px.G + [int]$px.B) -gt 12) {
                            $nonBlack++
                        }
                    }
                }
                if ($colors.Count -lt 16 -or $nonBlack -lt 100) {
                    return [pscustomobject]@{ ok = $false; reason = "POSITIVE_BLANK_OR_BLACK_SCREENSHOT($leaf`:colors=$($colors.Count)`:nonBlack=$nonBlack)" }
                }
            }
            catch {
                return [pscustomobject]@{ ok = $false; reason = "POSITIVE_CORRUPT_SCREENSHOT($leaf`:$($_.Exception.GetType().Name))" }
            }
            finally {
                if ($null -ne $bmp) { $bmp.Dispose() }
            }
        }
        return [pscustomobject]@{ ok = $true; reason = 'PASS' }
    }

    if ($ProcessExitCode -ne 1) {
        return [pscustomobject]@{ ok = $false; reason = "NEGATIVE_UNEXPECTED_EXIT_CODE(expected=1,actual=$ProcessExitCode,mode=$ExpectedMode)" }
    }
    if ($r.status -ne 'FAIL') {
        return [pscustomobject]@{ ok = $false; reason = "NEGATIVE_STATUS_NOT_FAIL(status=$($r.status))" }
    }
    if ([string]$r.negativeProbeMode -ne $ExpectedMode) {
        return [pscustomobject]@{ ok = $false; reason = "NEGATIVE_MODE_MISMATCH(expected=$ExpectedMode,actual=$($r.negativeProbeMode))" }
    }
    $failMsg = [string]$r.failure
    if (-not $failMsg.StartsWith('INCOMPLETE_PHASE4_SMOKE:', [StringComparison]::Ordinal)) {
        return [pscustomobject]@{ ok = $false; reason = "NEGATIVE_WRONG_FAILURE_CLASS($failMsg)" }
    }
    $causeOk = $false
    switch ($ExpectedMode) {
        'missing_receipt' {
            $causeOk = ($r.realTileMarkSubmitted -eq $true) -and ($r.realTileMarkReceiptApplied -eq $true) -and
                       ($r.realTileMarkRiverTracked -eq $true) -and
                       ($r.realSleeveTriggerPointReached -eq $true) -and ($r.realSleeveBloomOffered -eq $true) -and ($r.realSleeveCardClicked -eq $true) -and
                       (-not [string]::IsNullOrWhiteSpace([string]$r.sleeveRequestId)) -and
                       ($r.realSleeveCostVerified -eq $true) -and ([int]$r.realSleeveExpectedCost -eq 10) -and ([int]$r.realSleeveActualCost -eq 10) -and
                       ($r.realSleeveEntityVerified -eq $true) -and ([int]$r.realSleeveExpectedEntityId -ge 0) -and ([int]$r.realSleeveActualEntityId -eq [int]$r.realSleeveExpectedEntityId) -and
                       ($r.realSleeveReceiptApplied -eq $false) -and ($failMsg -match 'sleeveRcpt=False')
        }
        'missing_offer' {
            $causeOk = ($r.realTileMarkSubmitted -eq $true) -and ($r.realTileMarkReceiptApplied -eq $true) -and
                       ($r.realTileMarkRiverTracked -eq $true) -and
                       ($r.realSleeveTriggerPointReached -eq $true) -and
                       ($r.realSleeveBloomOffered -eq $false) -and ($r.realSleeveCardClicked -eq $false) -and
                       ($failMsg -match 'sleeveOffer=False')
        }
        'wrong_entity' {
            $causeOk = ($r.realTileMarkSubmitted -eq $true) -and ($r.realTileMarkReceiptApplied -eq $true) -and
                       ($r.realTileMarkRiverTracked -eq $true) -and
                       ($r.realSleeveTriggerPointReached -eq $true) -and ($r.realSleeveBloomOffered -eq $true) -and ($r.realSleeveCardClicked -eq $true) -and
                       (-not [string]::IsNullOrWhiteSpace([string]$r.sleeveRequestId)) -and
                       ($r.realSleeveReceiptApplied -eq $true) -and
                       ($r.realSleeveCostVerified -eq $true) -and ([int]$r.realSleeveExpectedCost -eq 10) -and ([int]$r.realSleeveActualCost -eq 10) -and
                       ($r.realSleeveEntityVerified -eq $false) -and ($r.realSleeveChoiceExactResultVerified -eq $false) -and
                       ([int]$r.realSleeveExpectedEntityId -ge 0) -and ([int]$r.realSleeveActualEntityId -ge 0) -and
                       ([int]$r.realSleeveActualEntityId -ne [int]$r.realSleeveExpectedEntityId) -and
                       ($failMsg -match 'sleeveCost=True\(10/10\)') -and ($failMsg -match 'sleeveEnt=False')
        }
        default {
            return [pscustomobject]@{ ok = $false; reason = "UNKNOWN_NEGATIVE_MODE($ExpectedMode)" }
        }
    }
    if (-not $causeOk) {
        return [pscustomobject]@{ ok = $false; reason = "NEGATIVE_CAUSE_MISMATCH(mode=$ExpectedMode,failure=$failMsg)" }
    }
    return [pscustomobject]@{ ok = $true; reason = "VERIFIED_NEG_FAILURE($ExpectedMode)" }
}

function Invoke-WrapperSelfTests([string]$SelfRoot) {
    New-Item -ItemType Directory -Force -Path $SelfRoot | Out-Null
    $basePos = @{
        negativeProbeMode = ''
        status = 'PASS'
        failure = ''
        round1Id = 'm-r1'
        round2Id = 'm-r2'
        round3Id = 'm-r3'
        realTileMarkSubmitted = $true
        tileMarkRequestId = 'tm-1'
        realTileMarkReceiptApplied = $true
        realTileMarkRiverTracked = $true
        realTileMarkRiverTileId = 32
        realTileMarkRiverIndex = 0
        realSleeveTriggerPointReached = $true
        realSleeveBloomOffered = $true
        realSleeveCardClicked = $true
        sleeveRequestId = 'sl-1'
        realSleeveReceiptApplied = $true
        realSleeveExpectedCost = 10
        realSleeveActualCost = 10
        realSleeveCostVerified = $true
        realSleeveExpectedEntityId = 16
        realSleeveActualEntityId = 16
        realSleeveEntityVerified = $true
        realSleevePostStateKind = 'ImmediateDraw'
        realSleeveChoiceExactResultVerified = $true
        realOppLeftBubbleShown = $true
        realOppTopBubbleShown = $true
        realOppRightBubbleShown = $true
        realOppScreenHitsAndAntiPenetrationVerified = $true
        realOppDiscardAutoClosedBubble = $true
        realBubbleUiLayoutClear = $true
        roundChangeBubbleCleanupVerified = $true
        returnedToMenu = $true
        screenshots = @()
    }
    $shotNames = @(
        '01-v3-real-tilemark-preselect.png',
        '02-v3-real-tilemark-confirmed-river.png',
        '03-v3-real-sleeve-offer.png',
        '04-v3-real-sleeve-resolved.png',
        '05-v3-real-opp-left-flipped-bubble.png',
        '06-v3-real-opp-top-flipped-bubble.png',
        '07-v3-real-opp-right-flipped-bubble.png',
        '08-v3-real-opp-right-discard-autoclose.png'
    )
    Add-Type -AssemblyName System.Drawing
    $validShotTemplate = Join-Path $SelfRoot '_valid_shot_template.png'
    $bmpValid = New-Object System.Drawing.Bitmap(1280, 720)
    try {
        for ($bx = 0; $bx -lt 8; $bx++) {
            for ($by = 0; $by -lt 6; $by++) {
                $c = [System.Drawing.Color]::FromArgb(255, (($bx * 29 + 30) % 256), (($by * 37 + 45) % 256), ((($bx + $by) * 23 + 60) % 256))
                $g = [System.Drawing.Graphics]::FromImage($bmpValid)
                try {
                    $brush = New-Object System.Drawing.SolidBrush($c)
                    try { $g.FillRectangle($brush, ($bx * 160), ($by * 120), 160, 120) }
                    finally { $brush.Dispose() }
                }
                finally { $g.Dispose() }
            }
        }
        $bmpValid.Save($validShotTemplate, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bmpValid.Dispose() }

    $blackShotTemplate = Join-Path $SelfRoot '_black_shot_template.png'
    $bmpBlack = New-Object System.Drawing.Bitmap(1280, 720)
    try {
        $gBlack = [System.Drawing.Graphics]::FromImage($bmpBlack)
        try { $gBlack.Clear([System.Drawing.Color]::Black) }
        finally { $gBlack.Dispose() }
        $bmpBlack.Save($blackShotTemplate, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bmpBlack.Dispose() }

    function Write-ProbeDir([string]$Dir, [hashtable]$Data, [bool]$CreateShots) {
        New-Item -ItemType Directory -Force -Path $Dir | Out-Null
        $clone = @{} + $Data
        if ($CreateShots) {
            $paths = @()
            foreach ($s in $shotNames) {
                $p = Join-Path $Dir $s
                Copy-Item -LiteralPath $validShotTemplate -Destination $p -Force
                $paths += $p
            }
            $clone['screenshots'] = $paths
        }
        [IO.File]::WriteAllText((Join-Path $Dir 'v3-phase4-smoke-result.json'), ($clone | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
    }

    # 1. Valid positive passes
    $dOk = Join-Path $SelfRoot 'pos-ok'
    Write-ProbeDir $dOk $basePos $true
    $vOk = Validate-V3Phase4SmokeArtifact '' 0 $dOk
    if (-not $vOk.ok) { throw "Wrapper self-test pos-ok failed: $($vOk.reason)" }

    # 2. Positive exit=0 without JSON must fail
    $dPosNoJson = Join-Path $SelfRoot 'pos-no-json'
    New-Item -ItemType Directory -Force -Path $dPosNoJson | Out-Null
    $vPosNoJson = Validate-V3Phase4SmokeArtifact '' 0 $dPosNoJson
    if ($vPosNoJson.ok) { throw 'Wrapper self-test failed: accepted positive exit 0 with missing JSON.' }

    # 3. Positive exit=0 missing screenshot must fail
    $dPosNoShot = Join-Path $SelfRoot 'pos-no-shot'
    Write-ProbeDir $dPosNoShot $basePos $true
    Remove-Item -LiteralPath (Join-Path $dPosNoShot '05-v3-real-opp-left-flipped-bubble.png') -Force
    $vPosNoShot = Validate-V3Phase4SmokeArtifact '' 0 $dPosNoShot
    if ($vPosNoShot.ok) { throw 'Wrapper self-test failed: accepted positive with missing screenshot.' }

    # 4. Valid negative passes (missing_receipt, missing_offer, wrong_entity)
    $negOk = @{} + $basePos
    $negOk['status'] = 'FAIL'
    $negOk['negativeProbeMode'] = 'missing_receipt'
    $negOk['realSleeveReceiptApplied'] = $false
    $negOk['failure'] = 'INCOMPLETE_PHASE4_SMOKE:tm=True:tmRcpt=True:river=True(32@0):triggerReached=True:sleeveOffer=True:card=True:sleeveRcpt=False:sleeveCost=True(10/10):sleeveEnt=True(16/16):sleeveResult=True'
    $dNegOk = Join-Path $SelfRoot 'neg-ok'
    Write-ProbeDir $dNegOk $negOk $false
    $vNegOk = Validate-V3Phase4SmokeArtifact 'missing_receipt' 1 $dNegOk
    if (-not $vNegOk.ok) { throw "Wrapper self-test neg-ok failed: $($vNegOk.reason)" }

    $negOfferOk = @{} + $basePos
    $negOfferOk['status'] = 'FAIL'
    $negOfferOk['negativeProbeMode'] = 'missing_offer'
    $negOfferOk['realSleeveBloomOffered'] = $false
    $negOfferOk['realSleeveCardClicked'] = $false
    $negOfferOk['sleeveRequestId'] = ''
    $negOfferOk['realSleeveReceiptApplied'] = $false
    $negOfferOk['realSleeveCostVerified'] = $false
    $negOfferOk['realSleeveActualCost'] = 0
    $negOfferOk['realSleeveExpectedEntityId'] = -1
    $negOfferOk['realSleeveActualEntityId'] = -1
    $negOfferOk['realSleeveEntityVerified'] = $false
    $negOfferOk['realSleeveChoiceExactResultVerified'] = $false
    $negOfferOk['failure'] = 'INCOMPLETE_PHASE4_SMOKE:tm=True:tmRcpt=True:river=True(32@0):triggerReached=True:sleeveOffer=False:card=False:sleeveRcpt=False'
    $dNegOfferOk = Join-Path $SelfRoot 'neg-offer-ok'
    Write-ProbeDir $dNegOfferOk $negOfferOk $false
    $vNegOfferOk = Validate-V3Phase4SmokeArtifact 'missing_offer' 1 $dNegOfferOk
    if (-not $vNegOfferOk.ok) { throw "Wrapper self-test neg-offer-ok failed: $($vNegOfferOk.reason)" }

    $negWrongEntOk = @{} + $basePos
    $negWrongEntOk['status'] = 'FAIL'
    $negWrongEntOk['negativeProbeMode'] = 'wrong_entity'
    $negWrongEntOk['realSleeveActualEntityId'] = 124
    $negWrongEntOk['realSleeveEntityVerified'] = $false
    $negWrongEntOk['realSleeveChoiceExactResultVerified'] = $false
    $negWrongEntOk['failure'] = 'INCOMPLETE_PHASE4_SMOKE:tm=True:tmRcpt=True:river=True(32@0):triggerReached=True:sleeveOffer=True:card=True:sleeveRcpt=True:sleeveCost=True(10/10):sleeveEnt=False(124/16):sleeveResult=False'
    $dNegWrongEntOk = Join-Path $SelfRoot 'neg-wrong-entity-ok'
    Write-ProbeDir $dNegWrongEntOk $negWrongEntOk $false
    $vNegWrongEntOk = Validate-V3Phase4SmokeArtifact 'wrong_entity' 1 $dNegWrongEntOk
    if (-not $vNegWrongEntOk.ok) { throw "Wrapper self-test neg-wrong-entity-ok failed: $($vNegWrongEntOk.reason)" }

    # 5. Negative timeout exit=124 must fail even with JSON
    $vNeg124 = Validate-V3Phase4SmokeArtifact 'missing_receipt' 124 $dNegOk
    if ($vNeg124.ok) { throw 'Wrapper self-test failed: accepted negative timeout exit=124.' }

    # 6. Negative without JSON (startup crash) must fail
    $dNegNoJson = Join-Path $SelfRoot 'neg-no-json'
    New-Item -ItemType Directory -Force -Path $dNegNoJson | Out-Null
    $vNegNoJson = Validate-V3Phase4SmokeArtifact 'missing_receipt' 1 $dNegNoJson
    if ($vNegNoJson.ok) { throw 'Wrapper self-test failed: accepted negative crash without JSON.' }

    # 7. Negative wrong mode must fail
    $vNegMode = Validate-V3Phase4SmokeArtifact 'missing_offer' 1 $dNegOk
    if ($vNegMode.ok) { throw 'Wrapper self-test failed: accepted mismatched negativeProbeMode.' }

    # 8. Negative wrong cause (tmRcpt=False instead of sleeveRcpt=False) must fail
    $negWrongCause = @{} + $negOk
    $negWrongCause['realTileMarkReceiptApplied'] = $false
    $negWrongCause['realSleeveReceiptApplied'] = $true
    $negWrongCause['failure'] = 'INCOMPLETE_PHASE4_SMOKE:tm=True:tmRcpt=False:sleeveRcpt=True'
    $dNegCause = Join-Path $SelfRoot 'neg-wrong-cause'
    Write-ProbeDir $dNegCause $negWrongCause $false
    $vNegCause = Validate-V3Phase4SmokeArtifact 'missing_receipt' 1 $dNegCause
    if ($vNegCause.ok) { throw 'Wrapper self-test failed: accepted negative failure with wrong cause.' }

    # 9. Negative exit=0 must fail
    $vNegZero = Validate-V3Phase4SmokeArtifact 'missing_receipt' 0 $dNegOk
    if ($vNegZero.ok) { throw 'Wrapper self-test failed: accepted negative exit=0.' }

    # 10. Crash after JSON written (-1073741819) must fail
    $vNegCrash = Validate-V3Phase4SmokeArtifact 'missing_receipt' (-1073741819) $dNegOk
    if ($vNegCrash.ok) { throw 'Wrapper self-test failed: accepted negative crash exit=-1073741819.' }

    # 11. wrong_entity with wrong cost (11/10) must fail
    $negWrongFee = @{} + $negWrongEntOk
    $negWrongFee['realSleeveActualCost'] = 11
    $negWrongFee['realSleeveCostVerified'] = $false
    $negWrongFee['failure'] = 'INCOMPLETE_PHASE4_SMOKE:tm=True:tmRcpt=True:river=True(32@0):triggerReached=True:sleeveOffer=True:card=True:sleeveRcpt=True:sleeveCost=False(11/10):sleeveEnt=False(124/16):sleeveResult=False'
    $dNegWrongFee = Join-Path $SelfRoot 'neg-wrong-fee'
    Write-ProbeDir $dNegWrongFee $negWrongFee $false
    $vNegWrongFee = Validate-V3Phase4SmokeArtifact 'wrong_entity' 1 $dNegWrongFee
    if ($vNegWrongFee.ok) { throw 'Wrapper self-test failed: accepted wrong_entity with invalid fee 11/10.' }

    # 12. missing_offer without trigger point reached (early abort) must fail
    $negOfferNoTrigger = @{} + $negOfferOk
    $negOfferNoTrigger['realSleeveTriggerPointReached'] = $false
    $dNegOfferNoTrigger = Join-Path $SelfRoot 'neg-offer-no-trigger'
    Write-ProbeDir $dNegOfferNoTrigger $negOfferNoTrigger $false
    $vNegOfferNoTrigger = Validate-V3Phase4SmokeArtifact 'missing_offer' 1 $dNegOfferNoTrigger
    if ($vNegOfferNoTrigger.ok) { throw 'Wrapper self-test failed: accepted missing_offer before trigger point reached.' }

    # 13. Positive exit=0 with a decoded pure-black 1280x720 screenshot must fail
    $dPosBlack = Join-Path $SelfRoot 'pos-black-shot'
    Write-ProbeDir $dPosBlack $basePos $true
    Copy-Item -LiteralPath $blackShotTemplate -Destination (Join-Path $dPosBlack '03-v3-real-sleeve-offer.png') -Force
    $vPosBlack = Validate-V3Phase4SmokeArtifact '' 0 $dPosBlack
    if ($vPosBlack.ok -or $vPosBlack.reason -notmatch 'POSITIVE_BLANK_OR_BLACK_SCREENSHOT') {
        throw "Wrapper self-test failed: accepted pure-black PNG screenshot ($($vPosBlack.reason))."
    }

    # 14. Positive exit=0 with a corrupt non-empty screenshot file must fail
    $dPosCorrupt = Join-Path $SelfRoot 'pos-corrupt-shot'
    Write-ProbeDir $dPosCorrupt $basePos $true
    [IO.File]::WriteAllBytes((Join-Path $dPosCorrupt '03-v3-real-sleeve-offer.png'), [byte[]]@(137, 80, 78, 71, 0, 0, 0, 0))
    $vPosCorrupt = Validate-V3Phase4SmokeArtifact '' 0 $dPosCorrupt
    if ($vPosCorrupt.ok -or $vPosCorrupt.reason -notmatch 'POSITIVE_CORRUPT_SCREENSHOT') {
        throw "Wrapper self-test failed: accepted corrupt PNG screenshot ($($vPosCorrupt.reason))."
    }

    return 'PASS_ALL_WRAPPER_PROBES'
}

$unityMutexName = 'Local\MahjongV5P45UnityValidation'
$summaryLines = New-Object System.Collections.Generic.List[string]
$overallExit = 0

function Write-StageLine([string]$text) {
    $stamp = '[' + [DateTimeOffset]::UtcNow.ToString('o') + '] ' + $text
    Write-Host $stamp
    Add-Content -LiteralPath (Join-Path $logs 'runner.log') -Value $stamp -Encoding UTF8
}

function Record-Step([string]$name, [int]$exitCode, [string]$detail) {
    $line = '{0} exit={1} {2}' -f $name, $exitCode, $detail
    Write-StageLine $line
    $summaryLines.Add($line) | Out-Null
    if ($exitCode -ne 0 -and $script:overallExit -eq 0) {
        $script:overallExit = $exitCode
    }
}

function Read-TextSmart([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return '' }
    $fs = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $bytes = New-Object byte[] $fs.Length
        $offset = 0
        while ($offset -lt $bytes.Length) {
            $read = $fs.Read($bytes, $offset, $bytes.Length - $offset)
            if ($read -le 0) { break }
            $offset += $read
        }
    }
    finally {
        $fs.Dispose()
    }
    if ($bytes.Length -eq 0) { return '' }
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        return [Text.Encoding]::UTF8.GetString($bytes, 3, $bytes.Length - 3)
    }
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) {
        return [Text.Encoding]::Unicode.GetString($bytes, 2, $bytes.Length - 2)
    }
    return [Text.Encoding]::UTF8.GetString($bytes)
}

function Parse-UnityXml([string]$xmlPath) {
    if (-not (Test-Path -LiteralPath $xmlPath)) { return $null }
    [xml]$doc = Read-TextSmart $xmlPath
    $run = $doc.'test-run'
    if ($null -eq $run) { return $null }
    return [pscustomobject]@{
        total = [int]$run.total
        passed = [int]$run.passed
        failed = [int]$run.failed
        skipped = [int]$run.skipped
        result = [string]$run.result
    }
}

function Restore-UnitySideEffects {
    if ($OpponentCallGraphicsMatrix) {
        Write-StageLine 'Matrix mode preserves Unity side effects for provenance review.'
        return
    }
    $tracked = @(
        'unity/Mahjong.Unity/Assets/Art/UI/Fonts/NotoSansSC-Regular SDF.asset',
        'unity/Mahjong.Unity/Assets/Resources/PerformanceTestRunInfo.json',
        'unity/Mahjong.Unity/Assets/Resources/PerformanceTestRunInfo.json.meta',
        'unity/Mahjong.Unity/Assets/Resources/PerformanceTestRunSettings.json',
        'unity/Mahjong.Unity/Assets/Resources/PerformanceTestRunSettings.json.meta',
        'unity/Mahjong.Unity/Assets/Settings/UniversalRP.asset',
        'unity/Mahjong.Unity/ProjectSettings/ProjectSettings.asset'
    )
    & git -C $repo restore --worktree -- $tracked 2>$null
    $assetRoot = Join-Path $repo 'unity\Mahjong.Unity\Assets'
    foreach ($f in @(Get-ChildItem -LiteralPath $assetRoot -File -Filter 'InitTestScene*.unity' -ErrorAction SilentlyContinue)) {
        $rel = $f.FullName.Substring($repo.Length + 1).Replace('\', '/')
        if (@(& git -C $repo ls-files -- $rel).Count -eq 0) {
            Remove-Item -LiteralPath $f.FullName -Force -ErrorAction SilentlyContinue
            if (Test-Path ($f.FullName + '.meta')) { Remove-Item -LiteralPath ($f.FullName + '.meta') -Force -ErrorAction SilentlyContinue }
        }
    }
    $tmpl = Join-Path $repo 'unity\Mahjong.Unity\ProjectSettings\SceneTemplateSettings.json'
    if (Test-Path -LiteralPath $tmpl) {
        $rel = 'unity/Mahjong.Unity/ProjectSettings/SceneTemplateSettings.json'
        if (@(& git -C $repo ls-files -- $rel).Count -eq 0) { Remove-Item -LiteralPath $tmpl -Force -ErrorAction SilentlyContinue }
    }
}

function Invoke-ProcessWithHeartbeat(
    [string]$stepName,
    [string]$exePath,
    [string[]]$argList,
    [string]$stdoutLog,
    [string]$stderrLog,
    [int]$timeoutSec,
    [switch]$VisibleWindow) {
    $winStyle = if ($VisibleWindow) { 'Normal' } else { 'Hidden' }
    $p = Start-Process -FilePath $exePath -ArgumentList $argList -PassThru -WindowStyle $winStyle -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog
    $null = $p.Handle
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $nextBeat = $HeartbeatSeconds
    while (-not $p.HasExited) {
        if ($sw.Elapsed.TotalSeconds -ge $timeoutSec) {
            Write-StageLine ("TIMEOUT {0} after {1:n1}s; terminating pid={2}" -f $stepName, $sw.Elapsed.TotalSeconds, $p.Id)
            try { $p.Kill() } catch {}
            $p.WaitForExit(5000) | Out-Null
            return 124
        }
        if ($sw.Elapsed.TotalSeconds -ge $nextBeat) {
            Write-StageLine ("HEARTBEAT {0} elapsed={1:n0}s pid={2}" -f $stepName, $sw.Elapsed.TotalSeconds, $p.Id)
            $nextBeat += $HeartbeatSeconds
        }
        Start-Sleep -Milliseconds 500
    }
    $p.WaitForExit()
    if ($null -eq $p.ExitCode) { return 1 }
    return [int]$p.ExitCode
}

function Acquire-UnityMutexAndRun([string]$stepName, [scriptblock]$body) {
    $mutex = New-Object System.Threading.Mutex($false, $unityMutexName)
    $acquired = $false
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Write-StageLine ("WAIT_MUTEX {0} mutex={1}" -f $stepName, $unityMutexName)
    while (-not $acquired) {
        try {
            $acquired = $mutex.WaitOne(1000)
        }
        catch [System.Threading.AbandonedMutexException] {
            $acquired = $true
        }
        if (-not $acquired -and $sw.Elapsed.TotalSeconds -ge $MutexTimeoutSeconds) {
            $mutex.Dispose()
            Record-Step $stepName 124 'MUTEX_WAIT_TIMEOUT'
            return 124
        }
        if (-not $acquired -and ([int]$sw.Elapsed.TotalSeconds % $HeartbeatSeconds) -eq 0 -and $sw.Elapsed.TotalSeconds -ge $HeartbeatSeconds) {
            Write-StageLine ("MUTEX_HEARTBEAT {0} waited={1:n0}s" -f $stepName, $sw.Elapsed.TotalSeconds)
        }
    }
    try {
        & $body
    }
    finally {
        try { $mutex.ReleaseMutex() } catch {}
        $mutex.Dispose()
    }
}

# Stage 1: Shared DLL build & provenance parity
if (-not $SkipBuildShared) {
    Write-StageLine 'STAGE build-shared'
    $sharedLog = Join-Path $logs 'build-shared.log'
    if ($OpponentCallGraphicsMatrix) {
        & powershell.exe -NoProfile -File (Join-Path $repo 'tools\unity\build-shared.ps1') -Configuration $Configuration 2>&1 | Tee-Object -FilePath $sharedLog | Out-Null
    } else {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'tools\unity\build-shared.ps1') -Configuration $Configuration 2>&1 | Tee-Object -FilePath $sharedLog | Out-Null
    }
    $sharedExit = $LASTEXITCODE
    Record-Step 'build-shared' $sharedExit $sharedLog
}

$provLog = Join-Path $logs 'check-shared-plugins.log'
if ($OpponentCallGraphicsMatrix) {
    & powershell.exe -NoProfile -File (Join-Path $repo 'tools\unity\check-shared-plugins.ps1') 2>&1 | Tee-Object -FilePath $provLog | Out-Null
} else {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'tools\unity\check-shared-plugins.ps1') 2>&1 | Tee-Object -FilePath $provLog | Out-Null
}
Record-Step 'check-shared-plugins' $LASTEXITCODE $provLog

# Stage 2: .NET targeted & full assembly suites
if (-not $SkipDotnet -and $overallExit -eq 0) {
    $dotnetSuites = @(
        @{ name = 'dotnet-Contracts'; proj = 'dotnet/tests/Mahjong.Contracts.Tests/Mahjong.Contracts.Tests.csproj' },
        @{ name = 'dotnet-TableRuntime'; proj = 'dotnet/tests/Mahjong.TableRuntime.Tests/Mahjong.TableRuntime.Tests.csproj' },
        @{ name = 'dotnet-Client'; proj = 'dotnet/tests/Mahjong.Client.Tests/Mahjong.Client.Tests.csproj' },
        @{ name = 'dotnet-LocalHost'; proj = 'dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj' },
        @{ name = 'dotnet-TableModel'; proj = 'dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj' }
    )
    foreach ($suite in $dotnetSuites) {
        $outLog = Join-Path $logs ($suite.name + '.log')
        $ec = Invoke-ProcessWithHeartbeat $suite.name $DotnetPath @('test', (Join-Path $repo $suite.proj), '-c', $Configuration, '--no-restore', '--nologo', '-v:minimal') $outLog ($outLog + '.err') 300
        $txt = Read-TextSmart $outLog
        $m = [regex]::Match($txt, '(?m)^\s*(?:Passed!|已通过!|Failed!|失败!)\s*.*$')
        $detail = if ($m.Success) { $m.Value.Trim() } else { 'SUMMARY_UNAVAILABLE' }
        Record-Step $suite.name $ec ($outLog + ' | ' + $detail)
        if ($ec -ne 0) { break }
    }

    if ($overallExit -eq 0) {
        $trXml = Join-Path $xmlDir 'TileMarkLocationProjectionTests.xml'
        $trLog = Join-Path $logs 'TileMarkLocationProjectionTests.log'
        $ec = Invoke-ProcessWithHeartbeat 'TileMarkLocationProjectionTests' $DotnetPath @(
            'exec', (Join-Path $repo "dotnet/tests/Mahjong.TableRuntime.Tests/bin/$Configuration/net8.0/Mahjong.TableRuntime.Tests.dll"),
            '-class', 'Mahjong.TableRuntime.Tests.TileMarkLocationProjectionTests', '-xml', $trXml
        ) $trLog ($trLog + '.err') 120
        Record-Step 'TileMarkLocationProjectionTests' $ec $trXml

        $lhXml = Join-Path $xmlDir 'LocalTileMarkLocationTests.xml'
        $lhLog = Join-Path $logs 'LocalTileMarkLocationTests.log'
        $ec = Invoke-ProcessWithHeartbeat 'LocalTileMarkLocationTests' $DotnetPath @(
            'exec', (Join-Path $repo "dotnet/tests/Mahjong.LocalHost.Tests/bin/$Configuration/net8.0/Mahjong.LocalHost.Tests.dll"),
            '-class', 'Mahjong.LocalHost.Tests.LocalTileMarkLocationTests', '-xml', $lhXml
        ) $lhLog ($lhLog + '.err') 120
        Record-Step 'LocalTileMarkLocationTests' $ec $lhXml
    }
}

# Stage 3: Unity EditMode (no Table.unity mutation)
if (-not $SkipEditMode -and $overallExit -eq 0) {
    Acquire-UnityMutexAndRun 'Unity-EditMode' {
        $emXml = Join-Path $xmlDir 'EditMode.xml'
        $emLog = Join-Path $logs 'EditMode-unity.log'
        $emArgs = @(
            '-batchmode', '-job-worker-count', '1', '-projectPath', $project, '-runTests', '-testPlatform', 'EditMode',
            '-testFilter', $EditModeFilter, '-testResults', $emXml, '-logFile', $emLog
        )
        if ($ForceD3D11) { $emArgs += '-force-d3d11' }
        $ec = Invoke-ProcessWithHeartbeat 'Unity-EditMode' $UnityPath $emArgs (Join-Path $logs 'EditMode.stdout') (Join-Path $logs 'EditMode.stderr') $UnityTimeoutSeconds
        $parsed = Parse-UnityXml $emXml
        Restore-UnitySideEffects
        if ($ec -eq 0 -and ($null -eq $parsed -or $parsed.failed -gt 0 -or $parsed.total -le 0)) { $ec = 1 }
        $detail = if ($parsed) { "total=$($parsed.total) passed=$($parsed.passed) failed=$($parsed.failed) skipped=$($parsed.skipped)" } else { 'XML_MISSING' }
        Record-Step 'Unity-EditMode' $ec ($emXml + ' | ' + $detail)
    } | Out-Null
}

# Stage 4: Unity PlayMode with graphics (NO -nographics, NO -quit)
if ($OpponentCallGraphicsMatrix -and $overallExit -eq 0) {
    $gateProject = Join-Path $repo 'tools\unity\v3-motion-matrix-gate\V3MotionMatrixGate.csproj'
    $gateLog = Join-Path $logs 'matrix-gate-build.log'
    $gateExit = Invoke-ProcessWithHeartbeat 'matrix-gate-build' $DotnetPath @('build', $gateProject, '-c', 'Release', '--nologo', '--artifacts-path', (Join-Path $RunRoot 'matrix-gate')) $gateLog ($gateLog + '.err') 120
    Record-Step 'matrix-gate-build' $gateExit $gateLog
}
if (-not $SkipPlayMode -and $overallExit -eq 0) {
    Acquire-UnityMutexAndRun 'Unity-PlayMode' {
        $pmXml = Join-Path $xmlDir 'PlayMode-graphics.xml'
        $pmLog = Join-Path $logs 'PlayMode-graphics.log'
        $pmArgs = @(
            '-job-worker-count', '1', '-projectPath', $project, '-runTests', '-testPlatform', 'PlayMode',
            '-testFilter', $PlayModeFilter, '-testResults', $pmXml, '-logFile', $pmLog
        )
        if (-not $OpponentCallGraphicsMatrix) { $pmArgs = @('-batchmode') + $pmArgs }
        if ($ForceD3D11) { $pmArgs += '-force-d3d11' }
        if ($OpponentCallGraphicsMatrix) {
            $ec = Invoke-ProcessWithHeartbeat 'Unity-PlayMode' $UnityPath $pmArgs (Join-Path $logs 'PlayMode.stdout') (Join-Path $logs 'PlayMode.stderr') $UnityTimeoutSeconds -VisibleWindow
        } else {
            $ec = Invoke-ProcessWithHeartbeat 'Unity-PlayMode' $UnityPath $pmArgs (Join-Path $logs 'PlayMode.stdout') (Join-Path $logs 'PlayMode.stderr') $UnityTimeoutSeconds
        }
        $parsed = Parse-UnityXml $pmXml
        Restore-UnitySideEffects
        $logText = Read-TextSmart $pmLog
        $phase4GlyphPattern = 'UI_FONT_GLYPH_MISSING:(?:U\+(?:4E0A|5BB6|5BF9|4E0B|843D|6C57|5F20|8896|724C|975E|624B|9009)\b)'
        if ($logText -match $phase4GlyphPattern) {
            $ec = 1
            Record-Step 'Unity-PlayMode-Phase4GlyphCheck' 1 ('Phase 4 missing glyph detected: ' + $Matches[0])
        }
        if ($ec -eq 0 -and ($null -eq $parsed -or $parsed.failed -gt 0 -or $parsed.total -le 0)) { $ec = 1 }
        if ($OpponentCallGraphicsMatrix -and $ec -eq 0) {
            $gateDll = Join-Path $RunRoot 'matrix-gate\bin\V3MotionMatrixGate\release\V3MotionMatrixGate.dll'
            $gateOut = Join-Path $logs 'matrix-gate.log'
            $gateEc = Invoke-ProcessWithHeartbeat 'matrix-gate' $DotnetPath @($gateDll, $pmXml, $env:V3_SCREENSHOT_DIR) $gateOut ($gateOut + '.err') 120
            Record-Step 'Unity-OpponentCall-Matrix-Gate' $gateEc $gateOut
            if ($gateEc -ne 0) { $ec = 1 }
        }
        $detail = if ($parsed) { "total=$($parsed.total) passed=$($parsed.passed) failed=$($parsed.failed) skipped=$($parsed.skipped)" } else { 'XML_MISSING' }
        Record-Step 'Unity-PlayMode' $ec ($pmXml + ' | ' + $detail)
    } | Out-Null
}

# Stage 5: Optional Windows Player build (-PackageOnly unless -FullPlayerValidation, or reuse -ExistingPlayerExe) + Positive (visible window) & 3 Negative Probes
if ($IncludePlayer -and $overallExit -eq 0) {
    $exePath = ''
    if (-not [string]::IsNullOrWhiteSpace($ExistingPlayerExe)) {
        $exePath = $ExistingPlayerExe
        $pBuildExit = 0
        Record-Step 'Windows-Player-Build' 0 ("REUSED_EXISTING_PLAYER exe=$exePath")
    }
    else {
        $playerRunRoot = Join-Path $RunRoot 'pb'
        $buildOutLog = Join-Path $logs 'player-build-wrapper.log'
        $buildArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'tools\unity\build-g2-local-lite-player.ps1'),
            '-UnityPath', $UnityPath, '-DotnetPath', $DotnetPath, '-ModelPath', $ModelPath, '-PythonRuntimePath', $PythonRuntimePath,
            '-EncoderPath', $EncoderPath, '-EncoderSourceRoot', $EncoderSourceRoot,
            '-BeeBuildThreads', '1', '-BurstCompilerThreads', '1', '-JobWorkerCount', '1',
            '-RunRoot', $playerRunRoot
        )
        if (-not $FullPlayerValidation) { $buildArgs += '-PackageOnly' }
        if ($ForceD3D11) { $buildArgs += '-ForceD3D11' }
        & powershell.exe @buildArgs 2>&1 | Tee-Object -FilePath $buildOutLog | Out-Null
        $pBuildExit = $LASTEXITCODE
        Record-Step 'Windows-Player-Build' $pBuildExit $playerRunRoot
        $exePath = Join-Path $playerRunRoot 'player\Mahjong.exe'
    }
    if ($pBuildExit -eq 0) {
        if ([string]::IsNullOrWhiteSpace($SmokeDataRoot)) {
            $SmokeDataRoot = Join-Path (Split-Path -Parent $repo) ('s-' + [Guid]::NewGuid().ToString('N').Substring(0, 6))
        }
        $SmokeDataRoot = [IO.Path]::GetFullPath($SmokeDataRoot)
        New-Item -ItemType Directory -Force -Path $SmokeDataRoot | Out-Null
        $posDataDir = Join-Path $SmokeDataRoot '0'
        $posDir = Join-Path $RunRoot 'smoke-pos'
        $posPlayerLog = Join-Path $logs 'smoke-pos.player.log'
        $pEc = Invoke-ProcessWithHeartbeat 'Player-Smoke-Pos' $exePath @(
            '-smoke-data', $posDataDir, '-g2-local-lite-v3-phase4-smoke', $posDir,
            '-logFile', $posPlayerLog,
            '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720'
        ) (Join-Path $logs 'smoke-pos.stdout') (Join-Path $logs 'smoke-pos.stderr') $PlayerSmokeTimeoutSeconds -VisibleWindow
        $posVal = Validate-V3Phase4SmokeArtifact '' $pEc $posDir
        $posLogText = Read-TextSmart $posPlayerLog
        if ($posVal.ok -and $posLogText -match 'ReadPixels was called') {
            $posVal = [pscustomobject]@{ ok = $false; reason = 'POSITIVE_READPIXELS_NOT_INSIDE_DRAWING_FRAME' }
        }
        Record-Step 'Player-Smoke-Pos' $(if ($posVal.ok) { 0 } else { 1 }) ("procExit=$pEc window=Normal data=$posDataDir validation=$($posVal.reason) $posDir")

        $negIdx = 1
        foreach ($neg in @('missing_receipt', 'missing_offer', 'wrong_entity')) {
            $negDataDir = Join-Path $SmokeDataRoot ([string]$negIdx)
            $negIdx++
            $negDir = Join-Path $RunRoot ('smoke-neg-' + $neg)
            $negPlayerLog = Join-Path $logs "smoke-neg-$neg.player.log"
            $nEc = Invoke-ProcessWithHeartbeat ("Player-Smoke-Neg-$neg") $exePath @(
                '-smoke-data', $negDataDir, '-g2-local-lite-v3-phase4-smoke', $negDir,
                '-logFile', $negPlayerLog,
                '-v3-phase4-neg', $neg, '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720'
            ) (Join-Path $logs "smoke-neg-$neg.stdout") (Join-Path $logs "smoke-neg-$neg.stderr") $PlayerSmokeTimeoutSeconds
            $negVal = Validate-V3Phase4SmokeArtifact $neg $nEc $negDir
            Record-Step ("Player-Smoke-Neg-$neg") $(if ($negVal.ok) { 0 } else { 1 }) ("procExit=$nEc window=Hidden data=$negDataDir validation=$($negVal.reason) $negDir")
        }
        if ($IncludePhase5Player) {
            $phase5Dir = Join-Path $RunRoot 'smoke-phase5'
            $phase5Data = Join-Path $SmokeDataRoot '5'
            $phase5Log = Join-Path $logs 'smoke-phase5.player.log'
            $phase5Exit = Invoke-ProcessWithHeartbeat 'Player-Smoke-Phase5' $exePath @(
                '-smoke-data', $phase5Data, '-g2-local-lite-v3-phase5-smoke', $phase5Dir,
                '-logFile', $phase5Log, '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720'
            ) (Join-Path $logs 'smoke-phase5.stdout') (Join-Path $logs 'smoke-phase5.stderr') $PlayerSmokeTimeoutSeconds -VisibleWindow
            $ok = $false; $reason = 'RESULT_MISSING_OR_INVALID'
            $resultPath = Join-Path $phase5Dir 'v3-phase3-smoke-result.json'
            if (Test-Path -LiteralPath $resultPath) {
                try {
                    $r5 = (Read-TextSmart $resultPath) | ConvertFrom-Json
                    $ok = $phase5Exit -eq 0 -and $r5.status -eq 'PASS' -and $r5.roundsCompleted -ge 2 -and
                        $r5.nextRoundStateCleared -and $r5.phase5WallOpened -and $r5.phase5PageTurned -and
                        $r5.phase5Armed -and $r5.phase5Offer -and $r5.phase5Selected -and $r5.phase5Applied -and $r5.phase5FontCoverage -and $r5.phase5NoOverlap -and
                        (Test-Path -LiteralPath (Join-Path $phase5Dir 'phase5-wall-ordinary.png')) -and
                        (Test-Path -LiteralPath (Join-Path $phase5Dir 'phase5-wall-paged.png')) -and
                        (Test-Path -LiteralPath (Join-Path $phase5Dir 'phase5-real-beam-selected.png')) -and
                        (Test-Path -LiteralPath (Join-Path $phase5Dir 'phase5-real-beam-resolved.png'))
                    if ($ok -and (Read-TextSmart $phase5Log) -match 'ReadPixels was called') { $ok = $false }
                    if ($ok) {
                        Add-Type -AssemblyName System.Drawing
                        foreach ($shot in @('phase5-wall-ordinary.png', 'phase5-wall-paged.png', 'phase5-real-beam-selected.png', 'phase5-real-beam-resolved.png')) {
                            $bmp = $null
                            try {
                                $bmp = New-Object System.Drawing.Bitmap((Join-Path $phase5Dir $shot))
                                $colors = New-Object 'System.Collections.Generic.HashSet[int]'
                                $nonBlack = 0
                                for ($y = 0; $y -lt $bmp.Height; $y += 16) {
                                    for ($x = 0; $x -lt $bmp.Width; $x += 16) {
                                        $pixel = $bmp.GetPixel($x, $y)
                                        $null = $colors.Add($pixel.ToArgb())
                                        if (([int]$pixel.R + [int]$pixel.G + [int]$pixel.B) -gt 12) { $nonBlack++ }
                                    }
                                }
                                if ($bmp.Width -ne 1280 -or $bmp.Height -ne 720 -or $colors.Count -lt 16 -or $nonBlack -lt 100) { $ok = $false }
                            } catch { $ok = $false } finally { if ($bmp -ne $null) { $bmp.Dispose() } }
                        }
                    }
                    $requiredText = Get-Content -LiteralPath (Join-Path $project 'Assets/Resources/V3/phase5-wall-font-characters.txt') -Raw -Encoding UTF8
                    $phase5Codepoints = New-Object 'System.Collections.Generic.HashSet[int]'
                    foreach ($ch in $requiredText.ToCharArray()) { if (-not [char]::IsWhiteSpace($ch)) { $null = $phase5Codepoints.Add([int]$ch) } }
                    $null = $phase5Codepoints.Add(0x2713) # The wall uses vector check marks, never this glyph.
                    $glyphLog = Read-TextSmart $phase5Log
                    $missingPhase5 = New-Object 'System.Collections.Generic.HashSet[string]'
                    foreach ($match in [regex]::Matches($glyphLog, '(?:UI_FONT_GLYPH_MISSING:U\+|Unicode value \\u)([0-9A-Fa-f]{4,6})')) {
                        $point = [Convert]::ToInt32($match.Groups[1].Value, 16)
                        if ($phase5Codepoints.Contains($point)) { $null = $missingPhase5.Add(('U+{0:X4}' -f $point)) }
                    }
                    if ($missingPhase5.Count -gt 0) { $ok = $false; $reason = 'PHASE5_MISSING_GLYPH:' + (($missingPhase5 | Sort-Object) -join ',') }
                    else { $reason = if ($ok) { 'PASS' } else { "RESULT_FAILED:$($r5.failure)" } }
                } catch { $reason = 'RESULT_PARSE_FAILED' }
            }
            Record-Step 'Player-Smoke-Phase5' $(if ($ok) { 0 } else { 1 }) ("procExit=$phase5Exit window=Normal data=$phase5Data validation=$reason $phase5Dir")
        }
    }
}

if ($RunWrapperSelfTests) {
    try {
        $selfDir = Join-Path $RunRoot 'wrapper-selftest'
        $selfMsg = Invoke-WrapperSelfTests $selfDir
        Record-Step 'Wrapper-SelfTests' 0 $selfMsg
    }
    catch {
        Record-Step 'Wrapper-SelfTests' 1 $_.Exception.Message
    }
}

$summaryPath = Join-Path $RunRoot 'summary.txt'
[IO.File]::WriteAllLines($summaryPath, $summaryLines, (New-Object Text.UTF8Encoding($false)))
Write-StageLine ("FINISHED overallExit={0} summary={1}" -f $overallExit, $summaryPath)
exit $overallExit
