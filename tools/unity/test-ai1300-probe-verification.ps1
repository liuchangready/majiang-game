#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$EvidenceRoot,
    [Parameter(Mandatory=$true)][string]$DataRoot,
    [Parameter(Mandatory=$true)][string]$PlayerDirectory
)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$EvidenceRoot=[IO.Path]::GetFullPath($EvidenceRoot); $DataRoot=[IO.Path]::GetFullPath($DataRoot)
$PlayerDirectory=[IO.Path]::GetFullPath($PlayerDirectory)
if(-not $EvidenceRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or
   -not $DataRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or
   -not $PlayerDirectory.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or
   (Test-Path -LiteralPath $EvidenceRoot) -or (Test-Path -LiteralPath $DataRoot)){throw 'EvidenceRoot and DataRoot must be new under build.'}
$package=Join-Path $PlayerDirectory 'Mahjong_Data/StreamingAssets/LocalAi1300'
if (-not (Test-Path -LiteralPath (Join-Path $package 'model.onnx') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $package 'python/libriichi.pyd') -PathType Leaf)) {
    throw 'The selected Player does not contain the 1300 model and encoder.'
}
$null=New-Item -ItemType Directory -Path $EvidenceRoot,$DataRoot
$fixture=Join-Path $EvidenceRoot 'fixture'; $ai=Join-Path $fixture 'Mahjong_Data/StreamingAssets/LocalAi1300'
$null=New-Item -ItemType Directory -Path (Join-Path $ai 'python') -Force
$source=@'
using System;
using System.IO;
class FakePlayer {
    static int Main(string[] args) {
        string path = null;
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-logFile") path = args[i + 1];
        if (path == null) return 9;
        string which = Environment.GetEnvironmentVariable("AI1300_GUARD_CASE") ?? "";
        const string model = "9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0";
        const string encoder = "3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076";
        using (var writer = new StreamWriter(path)) {
            for (int seat = 1; seat <= 3; seat++) {
                if (which == "missing-seat" && seat == 3) continue;
                int calls = seat == 1 ? 2 : (seat == 2 ? 3 : 5);
                if (which == "zero-calls" && seat == 2) calls = 0;
                int applied = which == "zero-applied" && seat == 2 ? 0 : 1;
                writer.WriteLine("LOCAL_AI1300_PLAYER_PROBE seat=" + seat + " calls=" + calls + " applied=" + applied + " fallbacks=0 forced_selected=0 forced_applied=0 fallback_applied=0");
            }
            string hash = which == "bad-log-hash" ? new string('0', 64) : model;
            string encoderHash = which == "bad-log-encoder" ? new string('0', 64) : encoder;
            foreach (int latency in new[] { 9, 13, 20 })
                writer.WriteLine("reason=ORDINARY_MODEL_INFERRED detail=" + latency + " verified_model_sha256=" + hash + " verified_encoder_sha256=" + encoderHash);
            if (which != "missing-marker") writer.WriteLine("LOCAL_AI1300_PLAYER_PROBE_PASS");
        }
        return which == "native-error" ? 3 : 0;
    }
}
'@
$sourcePath=Join-Path $EvidenceRoot 'FakePlayer.cs'
[IO.File]::WriteAllText($sourcePath,$source,(New-Object Text.UTF8Encoding($false)))
$csc='C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $csc /nologo /target:exe "/out:$(Join-Path $fixture 'Mahjong.exe')" $sourcePath *> (Join-Path $EvidenceRoot 'compile.log')
if($LASTEXITCODE -ne 0){throw 'Could not compile isolated Player fixture.'}
Copy-Item -LiteralPath (Join-Path $package 'model.onnx') -Destination (Join-Path $ai 'model.onnx')
Copy-Item -LiteralPath (Join-Path $package 'python/libriichi.pyd') -Destination (Join-Path $ai 'python/libriichi.pyd')
$runner=Join-Path $PSScriptRoot 'run-ai1300-player-probe.ps1'
$checks=New-Object 'System.Collections.Generic.List[string]'
$dataIndex=0
$expectedReasons=@{'missing-seat'='SEAT_EVIDENCE_MISSING_3'; 'zero-calls'='SEAT_MODEL_NOT_APPLIED_2';
    'zero-applied'='SEAT_MODEL_NOT_APPLIED_2'; 'bad-log-hash'='PLAYER_MODEL_HASH_MISMATCH';
    'bad-log-encoder'='PLAYER_ENCODER_HASH_MISMATCH'; 'missing-marker'='PLAYER_PROBE_FAILED exit=0';
    'native-error'='PLAYER_PROBE_FAILED exit=3'}
try {
    foreach($case in @('positive','missing-seat','zero-calls','zero-applied','bad-log-hash','bad-log-encoder','missing-marker','native-error')) {
        $env:AI1300_GUARD_CASE=$case
        $dataIndex++; $output=Join-Path $EvidenceRoot $case; $data=Join-Path $DataRoot ([string]$dataIndex)
        $ErrorActionPreference='Continue'
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -PlayerDirectory $fixture -EvidenceRoot $output -DataRoot $data -TimeoutSeconds 15 *> (Join-Path $EvidenceRoot ($case+'.log'))
        $nativeExit=$LASTEXITCODE; $ErrorActionPreference='Stop'
        $summary=Get-Content (Join-Path $output 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        if($case -eq 'positive') {
            if($nativeExit -ne 0 -or $summary.status -ne 'PASS'){throw 'Nonzero multi-seat fixture failed.'}
            $result=Get-Content (Join-Path $output 'result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            if($result.inferenceCalls -ne 10 -or $result.inferenceDecisions -ne 3 -or $result.seats.Count -ne 3 -or
               $result.latencyMinMs -ne 9 -or $result.latencyMaxMs -ne 20 -or [math]::Abs($result.latencyMeanMs-14) -gt 0.0001){throw 'Incorrect seat total or latency statistics.'}
        } else {
            if($nativeExit -eq 0 -or $summary.status -ne 'FAIL' -or $summary.stage -ne 'VERIFY' -or (Test-Path (Join-Path $output 'result.json'))){throw "Negative case not rejected: $case"}
            if(-not ((Get-Content (Join-Path $output 'runner.log') -Raw -Encoding UTF8).Contains($expectedReasons[$case]))){throw "Wrong rejection reason: $case"}
        }
        $checks.Add("$case exit=$nativeExit stage=$($summary.stage) status=$($summary.status)")
    }
    foreach($asset in @('model.onnx','python/libriichi.pyd')) {
        $target=Join-Path $ai $asset
        [IO.File]::WriteAllText($target,'invalid asset')
        $case=if($asset -eq 'model.onnx'){'bad-model'}else{'bad-encoder'}
        $dataIndex++; $output=Join-Path $EvidenceRoot $case; $data=Join-Path $DataRoot ([string]$dataIndex)
        $ErrorActionPreference='Continue'
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -PlayerDirectory $fixture -EvidenceRoot $output -DataRoot $data *> (Join-Path $EvidenceRoot ($case+'.log'))
        $nativeExit=$LASTEXITCODE; $ErrorActionPreference='Stop'
        if($nativeExit -eq 0 -or (Test-Path $output) -or (Test-Path $data)){throw "Invalid asset was not rejected before launch: $case"}
        $expectedAssetReason=if($case -eq 'bad-model'){'Packaged model identity mismatch'}else{'Packaged encoder identity mismatch'}
        if(-not ((Get-Content (Join-Path $EvidenceRoot ($case+'.log')) -Raw -Encoding UTF8).Contains($expectedAssetReason))){throw "Wrong asset rejection reason: $case"}
        $checks.Add("$case exit=$nativeExit rejected_before_launch=true")
        Copy-Item -LiteralPath (Join-Path $package $asset) -Destination $target -Force
    }
    $checks.Add('result=PASS')
    [IO.File]::WriteAllLines((Join-Path $EvidenceRoot 'result.txt'),[string[]]$checks,(New-Object Text.UTF8Encoding($false)))
    $checks | ForEach-Object { Write-Output $_ }
} finally { Remove-Item Env:AI1300_GUARD_CASE -ErrorAction SilentlyContinue }
