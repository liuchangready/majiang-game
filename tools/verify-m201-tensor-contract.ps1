param(
    [string]$ManifestPath = "tests/ai-tensor-contract-v1/manifest.v1.json",
    [string]$SamplesPath = "tests/ai-tensor-contract-v1/samples.v1.json",
    [switch]$RunNegativeProbe
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-Sha256Hex([byte[]]$Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($Bytes)
        return ([System.BitConverter]::ToString($hash)).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Convert-FloatArrayToLeBytes([float[]]$Values) {
    $bytes = New-Object byte[] ($Values.Length * 4)
    $isLittleEndian = [System.BitConverter]::IsLittleEndian
    for ($i = 0; $i -lt $Values.Length; $i++) {
        $fb = [System.BitConverter]::GetBytes([single]$Values[$i])
        if (-not $isLittleEndian) {
            [Array]::Reverse($fb)
        }
        $bytes[$i * 4 + 0] = $fb[0]
        $bytes[$i * 4 + 1] = $fb[1]
        $bytes[$i * 4 + 2] = $fb[2]
        $bytes[$i * 4 + 3] = $fb[3]
    }
    return $bytes
}

function Test-IsFiniteFloat([single]$Value) {
    return (-not [single]::IsNaN($Value)) -and (-not [single]::IsInfinity($Value))
}

function Verify-ContractFiles([string]$mPath, [string]$sPath) {
    $errors = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $mPath)) {
        $errors.Add("MISSING_MANIFEST: $mPath")
        return @{ Passed = $false; Errors = $errors; Checks = 0; SampleCount = 0 }
    }
    if (-not (Test-Path -LiteralPath $sPath)) {
        $errors.Add("MISSING_SAMPLES: $sPath")
        return @{ Passed = $false; Errors = $errors; Checks = 0; SampleCount = 0 }
    }

    $checks = 0
    $mBytes = [System.IO.File]::ReadAllBytes($mPath)
    $sBytes = [System.IO.File]::ReadAllBytes($sPath)
    $mSha = Get-Sha256Hex $mBytes
    $sSha = Get-Sha256Hex $sBytes

    $m = ([System.Text.Encoding]::UTF8.GetString($mBytes)) | ConvertFrom-Json
    $s = ([System.Text.Encoding]::UTF8.GetString($sBytes)) | ConvertFrom-Json

    # 1. Version & SHA-256 integrity
    $checks++
    if ($m.schema_version -ne "ai-tensor-contract-v1") {
        $errors.Add("SCHEMA_VERSION_MISMATCH")
    }
    $checks++
    if ([int]$m.layout_version -ne 1 -or [int]$m.feature_version -ne 1) {
        $errors.Add("LAYOUT_OR_FEATURE_VERSION_MISMATCH")
    }
    $checks++
    if ($m.fixed_samples_sha256 -ne $sSha) {
        $errors.Add("SAMPLES_SHA256_MISMATCH: expected=$($m.fixed_samples_sha256) actual=$sSha")
    }
    $checks++
    if ($s.schema_version -ne $m.schema_version -or
        [int]$s.layout_version -ne [int]$m.layout_version -or
        [int]$s.feature_version -ne [int]$m.feature_version) {
        $errors.Add("SAMPLES_HEADER_VERSION_MISMATCH")
    }

    # 2. Expected tensor shapes from manifest
    $expectedShapes = @{}
    $totalInputFloats = 0
    foreach ($inp in $m.tensors.inputs) {
        $name = [string]$inp.name
        $shape = @()
        $prod = 1
        foreach ($d in $inp.single_shape) {
            $dv = [int]$d
            $shape += $dv
            $prod *= $dv
        }
        $checks++
        if ($prod -ne [int]$inp.single_element_count) {
            $errors.Add("MANIFEST_ELEMENT_COUNT_MISMATCH: $name")
        }
        $totalInputFloats += $prod
        $expectedShapes[$name] = $shape
    }
    $checks++
    if ($totalInputFloats -ne [int]$m.total_single_input_floats) {
        $errors.Add("MANIFEST_TOTAL_INPUT_FLOATS_MISMATCH: actual=$totalInputFloats")
    }

    $boardChCount = @($m.tensors.inputs[0].channels).Count
    $actFeatCount = @($m.tensors.inputs[1].features).Count
    $ctxFeatCount = @($m.tensors.inputs[3].features).Count
    $styleFeatCount = @($m.tensors.inputs[4].features).Count
    $optFeatCount = @($m.tensors.inputs[5].features).Count
    $checks++
    if ($boardChCount -ne 76 -or $actFeatCount -ne 24 -or $ctxFeatCount -ne 20 -or $styleFeatCount -ne 5 -or $optFeatCount -ne 28) {
        $errors.Add("MANIFEST_FEATURE_LIST_LENGTH_MISMATCH: board=$boardChCount act=$actFeatCount ctx=$ctxFeatCount style=$styleFeatCount opt=$optFeatCount")
    }

    # 3. Validate every sample
    $samplesById = @{}
    $sampleCount = 0
    foreach ($sample in $s.samples) {
        $sampleCount++
        $sid = [string]$sample.sample_id
        $samplesById[$sid] = $sample
        $vis = $sample.visible_input
        $et = $sample.expected_tensors
        $dec = $sample.expected_decode_and_fallback

        $reconstructed = @{}
        foreach ($tName in $expectedShapes.Keys) {
            $checks++
            $tObj = $et.$tName
            if ($null -eq $tObj) {
                $errors.Add("MISSING_TENSOR: $sid/$tName")
                continue
            }
            $expShape = $expectedShapes[$tName]
            $actShape = @($tObj.shape | ForEach-Object { [int]$_ })
            if (($actShape -join ",") -ne ($expShape -join ",")) {
                $errors.Add("SHAPE_MISMATCH: $sid/$tName expected=$($expShape -join ',') actual=$($actShape -join ',')")
                continue
            }
            $total = 1
            foreach ($d in $expShape) { $total *= $d }
            $dense = New-Object float[] $total

            $encoding = [string]$tObj.encoding
            if ($encoding -eq "dense_1d") {
                $vals = @($tObj.values)
                if ($vals.Count -ne $total) {
                    $errors.Add("DENSE_LENGTH_MISMATCH: $sid/$tName")
                    continue
                }
                for ($idx = 0; $idx -lt $vals.Count; $idx++) {
                    $fv = [single]$vals[$idx]
                    if (-not (Test-IsFiniteFloat $fv)) { $errors.Add("NON_FINITE: $sid/$tName[$idx]") }
                    if ($fv -eq 0.0) { $fv = [single]0.0 }
                    $dense[$idx] = $fv
                }
            }
            elseif ($encoding -eq "sparse_nonzero_2d") {
                $dim0 = $expShape[0]
                $dim1 = $expShape[1]
                $nz = @($tObj.non_zero_entries)
                if ($nz.Count -ne [int]$tObj.non_zero_count) {
                    $errors.Add("NONZERO_COUNT_MISMATCH: $sid/$tName")
                }
                $seenPos = New-Object 'System.Collections.Generic.HashSet[int]'
                foreach ($entry in $nz) {
                    $r = [int]$entry[0]
                    $c = [int]$entry[1]
                    $fv = [single]$entry[2]
                    if ($r -lt 0 -or $r -ge $dim0 -or $c -lt 0 -or $c -ge $dim1) {
                        $errors.Add("SPARSE_INDEX_OOB: $sid/$tName($r,$c)")
                        continue
                    }
                    $flat = $r * $dim1 + $c
                    if (-not $seenPos.Add($flat)) {
                        $errors.Add("SPARSE_DUPLICATE_INDEX: $sid/$tName($r,$c)")
                    }
                    if ((-not (Test-IsFiniteFloat $fv)) -or $fv -eq 0.0) {
                        $errors.Add("SPARSE_INVALID_VALUE: $sid/$tName($r,$c)=$fv")
                    }
                    $dense[$flat] = $fv
                }
            }
            else {
                $errors.Add("UNKNOWN_ENCODING: $sid/$tName=$encoding")
            }

            $actualSha = Get-Sha256Hex (Convert-FloatArrayToLeBytes $dense)
            $expectedSha = [string]$tObj.dense_float32_le_sha256
            $checks++
            if ($actualSha -ne $expectedSha) {
                $errors.Add("TENSOR_SHA256_MISMATCH: $sid/$tName expected=$expectedSha actual=$actualSha")
            }
            $reconstructed[$tName] = $dense
        }

        $ordMask = $reconstructed["legal_action_mask"]
        $ordFeat = $reconstructed["legal_action_features"]
        $cheatMask = $reconstructed["cheat_option_mask"]
        $cheatFeat = $reconstructed["cheat_option_features"]

        for ($i = 0; $i -lt 48; $i++) {
            $mv = $ordMask[$i]
            if ($mv -ne 0.0 -and $mv -ne 1.0) { $errors.Add("ORD_MASK_NON_BINARY: $sid[$i]=$mv") }
            if ($mv -eq 0.0) {
                for ($f = 0; $f -lt 24; $f++) {
                    if ($ordFeat[$i * 24 + $f] -ne 0.0) {
                        $errors.Add("ORD_PADDING_NOT_ZERO: $sid[$i,$f]")
                        break
                    }
                }
            }
        }
        $checks++

        for ($i = 0; $i -lt 65; $i++) {
            $mv = $cheatMask[$i]
            if ($mv -ne 0.0 -and $mv -ne 1.0) { $errors.Add("CHEAT_MASK_NON_BINARY: $sid[$i]=$mv") }
            if ($mv -eq 0.0) {
                for ($f = 0; $f -lt 28; $f++) {
                    if ($cheatFeat[$i * 28 + $f] -ne 0.0) {
                        $errors.Add("CHEAT_PADDING_NOT_ZERO: $sid[$i,$f]")
                        break
                    }
                }
            }
        }
        $checks++

        $cheatActive = [bool]$vis.CheatWindowActive
        $isOffer = [bool]$vis.IsOfferChoice
        $skipInf = $false
        if ($null -ne $dec.PSObject.Properties["skip_model_inference"]) {
            $skipInf = [bool]$dec.skip_model_inference
        }

        $checks++
        if (-not $cheatActive -or $isOffer -or $skipInf) {
            if ($cheatMask[0] -ne 0.0) {
                $errors.Add("SLOT0_MUST_BE_MASKED: $sid cheatActive=$cheatActive isOffer=$isOffer skipInf=$skipInf mask0=$($cheatMask[0])")
            }
        }
        else {
            if ($cheatMask[0] -ne 1.0) {
                $errors.Add("SLOT0_MUST_BE_ACTIVE_FOR_OPTIONAL_ACTIVATION: $sid")
            }
        }

        if (-not $skipInf) {
            $head = [string]$dec.head
            $sel = [int]$dec.selected_index
            $checks++
            if ($head -eq "ordinary") {
                $legalArr = @($vis.LegalActions)
                if ($sel -lt 0 -or $sel -ge 48 -or $ordMask[$sel] -ne 1.0 -or $sel -ge $legalArr.Count) {
                    $errors.Add("ORD_SELECTED_INDEX_INVALID: $sid idx=$sel")
                }
            }
            elseif ($head -eq "cheat") {
                if ($sel -lt 0 -or $sel -ge 65 -or $cheatMask[$sel] -ne 1.0) {
                    $errors.Add("CHEAT_SELECTED_INDEX_MASKED: $sid idx=$sel")
                }
                if ($sel -eq 0) {
                    if ($isOffer) { $errors.Add("CHEAT_PAID_OFFER_SELECTED_SLOT0: $sid") }
                }
                else {
                    $optsArr = @($vis.CheatOptions)
                    if (($sel - 1) -ge $optsArr.Count) {
                        $errors.Add("CHEAT_SELECTED_INDEX_OOB: $sid idx=$sel")
                    }
                    else {
                        $actualOptId = [string]$optsArr[$sel - 1].OptionId
                        $expectedOptId = [string]$dec.expected_original_option_id
                        if ($actualOptId -ne $expectedOptId) {
                            $errors.Add("CHEAT_REVERSE_LOOKUP_MISMATCH: $sid expected=$expectedOptId actual=$actualOptId")
                        }
                    }
                }
            }
        }
    }

    # 4. Invariance pairs check
    foreach ($pair in $s.invariance_pairs) {
        $pairId = [string]$pair.pair_id
        $sa = $samplesById[[string]$pair.sample_a]
        $sb = $samplesById[[string]$pair.sample_b]
        foreach ($tName in $pair.expect_identical_tensors) {
            $checks++
            $hA = [string]$sa.expected_tensors.$tName.dense_float32_le_sha256
            $hB = [string]$sb.expected_tensors.$tName.dense_float32_le_sha256
            if ($hA -ne $hB) {
                $errors.Add("INVARIANCE_PAIR_MISMATCH: $pairId/$tName $hA != $hB")
            }
        }
    }

    return @{
        Passed = ($errors.Count -eq 0)
        Errors = $errors
        Checks = $checks
        SampleCount = $sampleCount
        ManifestSha256 = $mSha
        SamplesSha256 = $sSha
    }
}

$result = Verify-ContractFiles -mPath $ManifestPath -sPath $SamplesPath
if (-not $result.Passed) {
    Write-Output "STATUS=FAIL checks=$($result.Checks) samples=$($result.SampleCount) errors=$($result.Errors.Count)"
    foreach ($err in $result.Errors) { Write-Output "ERROR: $err" }
    exit 1
}

Write-Output "STATUS=PASS checks=$($result.Checks) samples=$($result.SampleCount) manifest_sha256=$($result.ManifestSha256) samples_sha256=$($result.SamplesSha256)"

if ($RunNegativeProbe) {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("m201-neg-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tempDir | Out-Null
    try {
        $tamperedSamples = Join-Path $tempDir "samples.tampered.json"
        $tamperedManifest = Join-Path $tempDir "manifest.tampered.json"
        $sObj = ([System.IO.File]::ReadAllText($SamplesPath, [System.Text.Encoding]::UTF8)) | ConvertFrom-Json
        $s06 = $sObj.samples | Where-Object { $_.sample_id -eq "S06_cheat_sleeve_offer_octopus_third_present" } | Select-Object -First 1
        $s06.expected_tensors.cheat_option_mask.values[0] = 1.0
        $maskArr = New-Object float[] 65
        for ($i = 0; $i -lt 65; $i++) { $maskArr[$i] = [single]$s06.expected_tensors.cheat_option_mask.values[$i] }
        $s06.expected_tensors.cheat_option_mask.dense_float32_le_sha256 = Get-Sha256Hex (Convert-FloatArrayToLeBytes $maskArr)
        $tamperedJson = ($sObj | ConvertTo-Json -Depth 32)
        [System.IO.File]::WriteAllText($tamperedSamples, $tamperedJson, (New-Object System.Text.UTF8Encoding($false)))
        $tamperedSha = Get-Sha256Hex ([System.IO.File]::ReadAllBytes($tamperedSamples))

        $mText = [System.IO.File]::ReadAllText($ManifestPath, [System.Text.Encoding]::UTF8)
        $mText = $mText.Replace($result.SamplesSha256, $tamperedSha)
        [System.IO.File]::WriteAllText($tamperedManifest, $mText, (New-Object System.Text.UTF8Encoding($false)))

        $neg = Verify-ContractFiles -mPath $tamperedManifest -sPath $tamperedSamples
        if ($neg.Passed) {
            Write-Output "NEGATIVE_PROBE=FAIL (tampered paid-offer slot0=1.0 was unexpectedly accepted!)"
            exit 2
        }
        $hasSlot0Err = (@($neg.Errors | Where-Object { $_ -like "SLOT0_MUST_BE_MASKED:*" })).Count -gt 0
        if (-not $hasSlot0Err) {
            Write-Output "NEGATIVE_PROBE=FAIL (expected SLOT0_MUST_BE_MASKED, got: $($neg.Errors -join '; '))"
            exit 3
        }
        Write-Output "NEGATIVE_PROBE=PASS rejected_errors=$($neg.Errors.Count) first_error=$($neg.Errors[0])"
    }
    finally {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

exit 0
