#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$RunRoot)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$RunRoot=[IO.Path]::GetFullPath($RunRoot)
if(-not $RunRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $RunRoot)){throw 'RunRoot must be new under build.'}
$source=Join-Path $repo 'build/ai1300-r5-encoder-upstream-0cff2b52982b'
$candidate=Join-Path $repo 'build/r5e4a91'
$identity=Get-Content -LiteralPath (Join-Path $candidate 'identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if($identity.sourceHead -ne '0cff2b52982be5b1163aa9a62fb01f03ce91e0d2' -or
    $identity.encoderSha256 -ne '3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076'){throw 'Candidate identity mismatch.'}
if((& git -C $source rev-parse HEAD).Trim() -ne $identity.sourceHead -or @(& git -C $source status --porcelain).Count -ne 0){throw 'Encoder source is not the frozen clean revision.'}
$null=New-Item -ItemType Directory -Path $RunRoot
$staging=Join-Path $RunRoot 'source'; $null=New-Item -ItemType Directory -Path $staging
& git -C $source archive --format=tar -o (Join-Path $RunRoot 'upstream.tar') HEAD
if($LASTEXITCODE -ne 0){throw 'git archive failed.'}
& tar.exe -xf (Join-Path $RunRoot 'upstream.tar') -C $staging
if($LASTEXITCODE -ne 0){throw 'Source tar extraction failed.'}
Copy-Item -LiteralPath (Join-Path $candidate 'vendor') -Destination (Join-Path $staging 'vendor') -Recurse
$null=New-Item -ItemType Directory -Path (Join-Path $staging '.cargo') -Force
[IO.File]::WriteAllText((Join-Path $staging '.cargo/config.toml'),"[source.crates-io]`nreplace-with = 'vendored-sources'`n[source.vendored-sources]`ndirectory = 'vendor'`n",(New-Object Text.UTF8Encoding($false)))
Copy-Item -LiteralPath (Join-Path $repo 'tools/local-ai1300/dlltool-short-prefix.c') -Destination (Join-Path $staging 'dlltool-short-prefix.c')
Copy-Item -LiteralPath (Join-Path $repo 'tools/local-ai1300/build-encoder-candidate.ps1') -Destination (Join-Path $staging 'build-encoder-candidate.ps1')
Copy-Item -LiteralPath (Join-Path $repo 'build/r5licenses4a92') -Destination (Join-Path $staging 'toolchain-licenses') -Recurse
$sanitizedIdentity=[ordered]@{sourceHead=$identity.sourceHead;rust=$identity.rust;gcc=$identity.gcc;python=$identity.python;target=$identity.target;features=$identity.features;pyo3Cross=$identity.pyo3Cross;releaseLto=$identity.releaseLto;jobs=$identity.jobs;encoderSha256=$identity.encoderSha256}
[IO.File]::WriteAllText((Join-Path $staging 'build-identity.json'),(($sanitizedIdentity | ConvertTo-Json -Depth 4) + "`n"),(New-Object Text.UTF8Encoding($false)))
$metadata=Get-Content -LiteralPath (Join-Path $candidate 'cargo-metadata.stdout.log') -Raw -Encoding UTF8 | ConvertFrom-Json
$packages=@($metadata.packages | Sort-Object name,version | ForEach-Object {[ordered]@{name=$_.name;version=$_.version;license=$_.license;licenseFile=$(if($_.license_file){[IO.Path]::GetFileName([string]$_.license_file)}else{$null});source=$_.source;repository=$_.repository}})
[IO.File]::WriteAllText((Join-Path $staging 'dependency-licenses.json'),(($packages | ConvertTo-Json -Depth 5) + "`n"),(New-Object Text.UTF8Encoding($false)))
$recipe=@'
Encoder source: Equim-chan/Mortal commit 0cff2b52982be5b1163aa9a62fb01f03ce91e0d2 (AGPL-3.0-or-later).
Vendored dependencies and their license texts are under vendor/; dependency-licenses.json records Cargo metadata.
Windows x64 CPython 3.12; Rust 1.100.1 x86_64-pc-windows-gnu; WinLibs GCC 16.2.0 MSVCRT.
Set CARGO_BUILD_JOBS=1, CARGO_PROFILE_RELEASE_LTO=false, CARGO_PROFILE_RELEASE_CODEGEN_UNITS=8,
PYO3_CROSS=1, PYO3_CROSS_PYTHON_VERSION=3.12, PYO3_CROSS_PYTHON_IMPLEMENTATION=CPython,
PYO3_PYTHON to a Python 3.12 executable, and PYO3_MINGW_DLLTOOL to the compiled short-prefix wrapper.
Run cargo build --locked -p libriichi --lib --release --no-default-features --features pymod,pyo3/generate-import-lib.
Copy target/release/riichi.dll to libriichi.pyd. See the included build script and identity for complete inputs.
'@
[IO.File]::WriteAllText((Join-Path $staging 'BUILD-RECIPE.txt'),$recipe + "`n",(New-Object Text.UTF8Encoding($false)))
$zip=Join-Path $RunRoot 'encoder-source.zip'
function Run-Archive([string]$arguments,[string]$name,[int]$timeout){
    $s=New-Object Diagnostics.ProcessStartInfo; $s.FileName='D:/game_dev_tools/unity/Editor/Data/Tools/7z.exe'; $s.Arguments=$arguments; $s.WorkingDirectory=$staging
    $s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    $p=New-Object Diagnostics.Process;$p.StartInfo=$s;if(-not $p.Start()){throw "Cannot start $name"};$out=$p.StandardOutput.ReadToEndAsync();$err=$p.StandardError.ReadToEndAsync();$clock=[Diagnostics.Stopwatch]::StartNew();$next=30;$timedOut=$false
    while(-not $p.WaitForExit(1000)){if($clock.Elapsed.TotalSeconds -ge $timeout){$p.Kill();$p.WaitForExit();$timedOut=$true;break};if($clock.Elapsed.TotalSeconds -ge $next){Write-Host "HEARTBEAT stage=$name elapsedSeconds=$([int]$clock.Elapsed.TotalSeconds) pid=$($p.Id)";$next+=30}}
    $p.WaitForExit();[IO.File]::WriteAllText((Join-Path $RunRoot "$name.stdout.log"),$out.Result);[IO.File]::WriteAllText((Join-Path $RunRoot "$name.stderr.log"),$err.Result)
    if($timedOut -or $p.ExitCode -ne 0){throw "$name failed or timed out, native exit $($p.ExitCode)"};Write-Host "$name nativeExit=$($p.ExitCode)"
}
Run-Archive "a -tzip -mx=1 -bb0 -bd `"$zip`" .\*" 'archive' 900
Run-Archive "t -bb0 -bd `"$zip`"" 'archive-test' 600
$sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $RunRoot 'encoder-source.sha256'),$sha + "`n",(New-Object Text.UTF8Encoding($false)))
Write-Host "ENCODER_SOURCE_PACKAGED sha256=$sha packages=$($packages.Count)"
