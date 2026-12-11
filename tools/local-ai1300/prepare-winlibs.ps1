#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$RunRoot,[string]$ExistingArchive)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$build=[IO.Path]::GetFullPath((Join-Path $repo 'build')) + [IO.Path]::DirectorySeparatorChar
$RunRoot=[IO.Path]::GetFullPath($RunRoot)
if(-not $RunRoot.StartsWith($build,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $RunRoot)){throw 'RunRoot must be new under build.'}
$null=New-Item -ItemType Directory -Path $RunRoot
function Run-Bounded([string]$file,[string]$arguments,[string]$name,[int]$timeout){
    $s=New-Object Diagnostics.ProcessStartInfo; $s.FileName=$file; $s.Arguments=$arguments; $s.WorkingDirectory=$RunRoot
    $s.UseShellExecute=$false; $s.CreateNoWindow=$true; $s.RedirectStandardOutput=$true; $s.RedirectStandardError=$true
    $p=New-Object Diagnostics.Process; $p.StartInfo=$s; if(-not $p.Start()){throw "Cannot start $name"}
    $out=$p.StandardOutput.ReadToEndAsync(); $err=$p.StandardError.ReadToEndAsync(); $clock=[Diagnostics.Stopwatch]::StartNew(); $next=30; $timedOut=$false
    while(-not $p.WaitForExit(1000)){
        if($clock.Elapsed.TotalSeconds -ge $timeout){$p.Kill();$p.WaitForExit();$timedOut=$true;break}
        if($clock.Elapsed.TotalSeconds -ge $next){Write-Host "HEARTBEAT stage=$name elapsedSeconds=$([int]$clock.Elapsed.TotalSeconds) pid=$($p.Id)";$next+=30}
    }
    $p.WaitForExit();[IO.File]::WriteAllText((Join-Path $RunRoot "$name.stdout.log"),$out.Result);[IO.File]::WriteAllText((Join-Path $RunRoot "$name.stderr.log"),$err.Result)
    if($timedOut){throw "$name timed out"};if($p.ExitCode -ne 0){throw "$name failed with native exit $($p.ExitCode)"};Write-Host "$name nativeExit=$($p.ExitCode)"
}
$archive=Join-Path $RunRoot 'winlibs.7z'
$url='https://github.com/brechtsanders/winlibs_mingw/releases/download/16.2.0posix-23.1.3-14.0.0-msvcrt-r3/winlibs-x86_64-posix-seh-gcc-16.2.0-mingw-w64msvcrt-14.0.0-r3.7z'
if ($ExistingArchive) {
    Copy-Item -LiteralPath ([IO.Path]::GetFullPath($ExistingArchive)) -Destination $archive
    Write-Host 'Reused a copied archive from the preserved previous attempt; it will be rehashed.'
} else {
    Run-Bounded 'curl.exe' "--fail --location --silent --show-error --max-time 600 --output `"$archive`" $url" 'download' 620
}
if((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'e74df1e528fe6506646edb1c1b06de3e9a78fbb79b45dad6e284161bba4138fb'){throw 'WinLibs SHA-256 mismatch'}
Run-Bounded 'D:/game_dev_tools/unity/Editor/Data/Tools/7z.exe' "x `"$archive`" -o`"$RunRoot`" -y -bd" 'extract' 600
if(-not(Test-Path -LiteralPath (Join-Path $RunRoot 'mingw64/bin/gcc.exe') -PathType Leaf)){throw 'GCC missing.'}
$exceptionLib=Get-ChildItem -LiteralPath (Join-Path $RunRoot 'mingw64') -Filter 'libgcc_eh.a' -File -Recurse | Select-Object -First 1
if($null -eq $exceptionLib){throw 'GCC exception runtime missing.'}
Write-Host "WINLIBS_READY root=$RunRoot exceptionLibrary=$($exceptionLib.FullName)"
