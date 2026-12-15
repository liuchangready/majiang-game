#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$RunRoot,[string]$GccBin)
$ErrorActionPreference = 'Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$RunRoot=[IO.Path]::GetFullPath($RunRoot)
if(-not $RunRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $RunRoot)){throw 'RunRoot must be new under build.'}
$null=New-Item -ItemType Directory -Path $RunRoot
$source=Join-Path $repo 'build/ai1300-r5-encoder-upstream-0cff2b52982b'
$head=(& git -C $source rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $head -ne '0cff2b52982be5b1163aa9a62fb01f03ce91e0d2'){throw 'Encoder source identity mismatch.'}
$tool=Join-Path $repo 'build/r5tc4a8c'
$env:RUSTUP_HOME=Join-Path $tool 'rustup'; $env:CARGO_HOME=Join-Path $tool 'cargo'
if (-not $GccBin) { $GccBin=Join-Path $tool 'w64devkit/bin' }
$GccBin=[IO.Path]::GetFullPath($GccBin)
if(-not(Test-Path -LiteralPath (Join-Path $GccBin 'gcc.exe') -PathType Leaf)){throw 'GCC executable missing.'}
$env:AI1300_REAL_DLLTOOL=Join-Path $GccBin 'dlltool.exe'
if(-not(Test-Path -LiteralPath $env:AI1300_REAL_DLLTOOL -PathType Leaf)){throw 'MinGW dlltool executable missing.'}
$env:PATH=$GccBin + [IO.Path]::PathSeparator + $env:PATH
$wrapper=Join-Path $RunRoot 'dlltool-short-prefix.exe'
& (Join-Path $GccBin 'gcc.exe') -O2 (Join-Path $repo 'tools/local-ai1300/dlltool-short-prefix.c') -o $wrapper
if($LASTEXITCODE -ne 0 -or -not(Test-Path -LiteralPath $wrapper -PathType Leaf)){throw 'Could not build dlltool path wrapper.'}
$env:PYO3_MINGW_DLLTOOL=$wrapper
$env:CARGO_TARGET_DIR=Join-Path $RunRoot 'target'
$env:CARGO_BUILD_JOBS='1'; $env:CARGO_PROFILE_RELEASE_LTO='false'; $env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS='8'
# The embedded Python intentionally has no development libs.  PyO3's
# python3-dll-a generator is selected through its documented cross configuration.
$env:PYO3_PYTHON=Join-Path $repo 'build/ai1300-r4-runtime-bd704547f23e4ab58e5cb6cb2f1c389d/python/python.exe'
$env:PYO3_CROSS='1'; $env:PYO3_CROSS_PYTHON_VERSION='3.12'; $env:PYO3_CROSS_PYTHON_IMPLEMENTATION='CPython'
$cargo=Join-Path $env:CARGO_HOME 'bin/cargo.exe'
function Run-Bounded([string]$arguments,[string]$name,[int]$timeout) {
    $s=New-Object Diagnostics.ProcessStartInfo; $s.FileName=$cargo; $s.Arguments=$arguments; $s.WorkingDirectory=$source
    $s.UseShellExecute=$false; $s.CreateNoWindow=$true; $s.RedirectStandardOutput=$true; $s.RedirectStandardError=$true
    $p=New-Object Diagnostics.Process; $p.StartInfo=$s
    if(-not $p.Start()){throw "Failed to launch $name"}
    $out=$p.StandardOutput.ReadToEndAsync(); $err=$p.StandardError.ReadToEndAsync(); $clock=[Diagnostics.Stopwatch]::StartNew(); $next=30; $timedOut=$false
    while(-not $p.WaitForExit(1000)) {
        if($clock.Elapsed.TotalSeconds -ge $timeout){
            # This PID and its descendants belong to this invocation; do not target other toolchains.
            & taskkill.exe /PID $p.Id /T /F | Out-Null
            $p.WaitForExit(); $timedOut=$true; break
        }
        if($clock.Elapsed.TotalSeconds -ge $next){Write-Host "HEARTBEAT stage=$name elapsedSeconds=$([int]$clock.Elapsed.TotalSeconds) pid=$($p.Id)"; $next+=30}
    }
    $p.WaitForExit()
    [IO.File]::WriteAllText((Join-Path $RunRoot "$name.stdout.log"),$out.Result)
    [IO.File]::WriteAllText((Join-Path $RunRoot "$name.stderr.log"),$err.Result)
    if($timedOut){throw "$name exceeded $timeout seconds"}
    if($p.ExitCode -ne 0){throw "$name failed with native exit $($p.ExitCode)"}
    Write-Host "$name nativeExit=$($p.ExitCode)"
}
Run-Bounded 'build --locked -p libriichi --lib --release --no-default-features --features pymod,pyo3/generate-import-lib' 'cargo-build' 1800
$binary=Join-Path $env:CARGO_TARGET_DIR 'release/riichi.dll'
if(-not(Test-Path -LiteralPath $binary -PathType Leaf)){throw 'Expected encoder DLL missing.'}
Copy-Item -LiteralPath $binary -Destination (Join-Path $RunRoot 'libriichi.pyd')
Run-Bounded "vendor --locked `"$(Join-Path $RunRoot 'vendor')`"" 'cargo-vendor' 900
Run-Bounded 'metadata --locked --format-version 1' 'cargo-metadata' 600
$record=[ordered]@{ sourceHead=$head; rust='1.100.1'; gcc='16.2.0'; python='3.12'; target='x86_64-pc-windows-gnu';
    features='pymod,pyo3/generate-import-lib'; pyo3Cross='CPython 3.12'; dlltool=$env:AI1300_REAL_DLLTOOL; dlltoolWrapper=$wrapper; releaseLto=$false; jobs=1; gccBin=$GccBin;
    encoderSha256=(Get-FileHash -LiteralPath (Join-Path $RunRoot 'libriichi.pyd') -Algorithm SHA256).Hash.ToLowerInvariant() }
[IO.File]::WriteAllText((Join-Path $RunRoot 'identity.json'),(($record | ConvertTo-Json) + "`n"),(New-Object Text.UTF8Encoding($false)))
Write-Host "ENCODER_CANDIDATE_BUILT root=$RunRoot sha256=$($record.encoderSha256)"
