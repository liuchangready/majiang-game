#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$RunRoot)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build = [IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$RunRoot = [IO.Path]::GetFullPath($RunRoot)
if (-not $RunRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $RunRoot)) { throw 'RunRoot must be a new directory under this worktree build/.' }
$null = New-Item -ItemType Directory -Path $RunRoot
$env:RUSTUP_HOME = Join-Path $RunRoot 'rustup'
$env:CARGO_HOME = Join-Path $RunRoot 'cargo'
$env:RUSTUP_INIT_SKIP_PATH_CHECK = 'yes'
function Run-Bounded([string]$file,[string]$arguments,[string]$name,[int]$timeout) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$file; $start.Arguments=$arguments; $start.WorkingDirectory=$RunRoot
    $start.UseShellExecute=$false; $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $p=New-Object Diagnostics.Process; $p.StartInfo=$start
    if(-not $p.Start()){throw "Failed to launch owned process $name"}
    $out=$p.StandardOutput.ReadToEndAsync(); $err=$p.StandardError.ReadToEndAsync()
    $clock=[Diagnostics.Stopwatch]::StartNew(); $next=30
    while(-not $p.WaitForExit(1000)) {
        if($clock.Elapsed.TotalSeconds -ge $timeout){$p.Kill(); $p.WaitForExit(); throw "$name exceeded $timeout seconds"}
        if($clock.Elapsed.TotalSeconds -ge $next){Write-Host "HEARTBEAT stage=$name elapsedSeconds=$([int]$clock.Elapsed.TotalSeconds) pid=$($p.Id)"; $next+=30}
    }
    $p.WaitForExit()
    [IO.File]::WriteAllText((Join-Path $RunRoot "$name.stdout.log"),$out.Result)
    [IO.File]::WriteAllText((Join-Path $RunRoot "$name.stderr.log"),$err.Result)
    if($p.ExitCode -ne 0){throw "$name failed with native exit $($p.ExitCode)"}
    Write-Host "$name nativeExit=$($p.ExitCode)"
}
$rustup = Join-Path $RunRoot 'rustup-init.exe'
$devkit = Join-Path $RunRoot 'w64devkit.7z.exe'
Run-Bounded 'curl.exe' "--fail --location --silent --show-error --max-time 300 --output `"$rustup`" https://static.rust-lang.org/rustup/dist/x86_64-pc-windows-gnu/rustup-init.exe" 'download-rustup' 320
Run-Bounded 'curl.exe' "--fail --location --silent --show-error --max-time 300 --output `"$devkit`" https://github.com/skeeto/w64devkit/releases/download/v2.12.0/w64devkit-x64-2.12.0.7z.exe" 'download-devkit' 320
if((Get-FileHash -LiteralPath $rustup -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'f6289656ce42e1099f3cbc6f10ef6321dfde54773faf599dd36fd3b1f07d9103'){throw 'rustup SHA-256 mismatch'}
if((Get-FileHash -LiteralPath $devkit -Algorithm SHA256).Hash.ToLowerInvariant() -ne '1d4842404cc394b15e49978707e8995c8ba29da366bcd2c34561381ddd556d5e'){throw 'w64devkit SHA-256 mismatch'}
Run-Bounded $devkit "-y -o`"$RunRoot`"" 'extract-devkit' 180
$gcc = Join-Path $RunRoot 'w64devkit/bin/gcc.exe'
if(-not(Test-Path -LiteralPath $gcc -PathType Leaf)){throw 'Extracted gcc missing.'}
$env:PATH = (Split-Path $gcc) + [IO.Path]::PathSeparator + $env:PATH
Run-Bounded $rustup '-y --no-modify-path --default-host x86_64-pc-windows-gnu --default-toolchain 1.100.1 --profile minimal' 'install-rustup' 1200
Run-Bounded (Join-Path $env:CARGO_HOME 'bin/rustc.exe') '--version --verbose' 'rust-version' 30
Run-Bounded $gcc '--version' 'gcc-version' 30
Write-Host "TOOLCHAIN_READY root=$RunRoot"
