#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$PlayerExe,
    [Parameter(Mandatory=$true)][string]$EvidenceRoot,
    [ValidateRange(1,600)][int]$TotalTimeoutSeconds = 180,
    [ValidateRange(1,60)][int]$CaptureSeconds = 30,
    [string]$CancelFile,
    [string]$StartCaptureFile,
    [switch]$CaptureWorker,
    [int]$OwnedPid = 0
)
$ErrorActionPreference = 'Stop'
$exe = [IO.Path]::GetFullPath($PlayerExe)
$root = [IO.Path]::GetFullPath($EvidenceRoot)
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$buildPrefix = [IO.Path]::GetFullPath((Join-Path $workspace 'build')) + [IO.Path]::DirectorySeparatorChar
if (-not $exe.StartsWith($buildPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    -not $root.StartsWith($buildPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'PATH_OUTSIDE_WORKTREE_BUILD' }
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'PLAYER_EXE_MISSING' }
if ($CaptureWorker) {
    $p = Get-Process -Id $OwnedPid -ErrorAction Stop
    if (-not [string]::Equals($p.Path, $exe, [StringComparison]::OrdinalIgnoreCase)) { throw 'PID_EXE_MISMATCH' }
    $p.Refresh(); $handle = $p.MainWindowHandle
    if ($handle -eq [IntPtr]::Zero) { throw 'OWNED_WINDOW_UNAVAILABLE' }
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class V3OwnedCapture {
 [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left,Top,Right,Bottom; }
 [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; }
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
 [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
 [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
"@
    $previousDpi = [V3OwnedCapture]::SetThreadDpiAwarenessContext([IntPtr](-4))
    if ($previousDpi -eq [IntPtr]::Zero) { throw 'DPI_CONTEXT_FAILED' }
    try {
    $owner = 0; [void][V3OwnedCapture]::GetWindowThreadProcessId($handle, [ref]$owner)
    if ($owner -ne $OwnedPid) { throw 'WINDOW_PID_MISMATCH' }
    $frames = Join-Path $root 'frames'; New-Item -ItemType Directory -Path $frames | Out-Null
    $csv = Join-Path $root 'frames.csv'; 'frame,utc,elapsed_ms,window_left,window_top,window_width,window_height,client_left,client_top,client_width,client_height,window_dpi' | Set-Content -Encoding UTF8 $csv
    $watch = [Diagnostics.Stopwatch]::StartNew(); $n = 0
    while ($watch.Elapsed.TotalSeconds -lt $CaptureSeconds) {
        $p.Refresh(); if ($p.HasExited) { break }; if ($p.MainWindowHandle -ne $handle) { throw 'WINDOW_CHANGED' }
        $rect = New-Object V3OwnedCapture+RECT; if (-not [V3OwnedCapture]::GetWindowRect($handle,[ref]$rect)) { throw 'WINDOW_RECT_FAILED' }
        $client = New-Object V3OwnedCapture+RECT; $origin = New-Object V3OwnedCapture+POINT
        if (-not [V3OwnedCapture]::GetClientRect($handle,[ref]$client) -or -not [V3OwnedCapture]::ClientToScreen($handle,[ref]$origin)) { throw 'CLIENT_RECT_FAILED' }
        $w = $rect.Right - $rect.Left; $h = $rect.Bottom - $rect.Top; if ($w -le 0 -or $h -le 0) { throw 'WINDOW_SIZE_INVALID' }
        $cw = $client.Right - $client.Left; $ch = $client.Bottom - $client.Top
        if ($cw -le 0 -or $ch -le 0 -or $origin.X -lt $rect.Left -or $origin.Y -lt $rect.Top -or $origin.X + $cw -gt $rect.Right -or $origin.Y + $ch -gt $rect.Bottom) { throw 'CLIENT_OUTSIDE_WINDOW' }
        $bmp = New-Object Drawing.Bitmap($w,$h); $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
        try { $ok = [V3OwnedCapture]::PrintWindow($handle,$dc,2) } finally { $g.ReleaseHdc($dc); $g.Dispose() }
        if (-not $ok) { $bmp.Dispose(); throw 'PRINT_WINDOW_FAILED' }
        $name = 'frame-{0:D5}.png' -f $n; $bmp.Save((Join-Path $frames $name),[Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        Add-Content -Encoding UTF8 $csv ('{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11}' -f $name,[DateTimeOffset]::UtcNow.ToString('o'),$watch.ElapsedMilliseconds,$rect.Left,$rect.Top,$w,$h,$origin.X,$origin.Y,$cw,$ch,[V3OwnedCapture]::GetDpiForWindow($handle))
        $n++; Start-Sleep -Milliseconds 20
    }
    if ($n -eq 0) { throw 'NO_FRAMES' }
    } finally { [void][V3OwnedCapture]::SetThreadDpiAwarenessContext($previousDpi) }
    exit 0
}
if (Test-Path -LiteralPath $root) { throw 'EVIDENCE_ROOT_EXISTS' }
if ($StartCaptureFile) {
    $StartCaptureFile = [IO.Path]::GetFullPath($StartCaptureFile)
    if (-not $StartCaptureFile.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'START_FILE_OUTSIDE_EVIDENCE_ROOT' }
    if (Test-Path -LiteralPath $StartCaptureFile) { throw 'START_FILE_ALREADY_EXISTS' }
}
$data = Join-Path $root 'data'; $log = Join-Path $root 'runner.log'; $playerLog = Join-Path $root 'player.log'
if ((Join-Path $data 'G2LocalLite/runs/20261120T000000000Z-00000000000000000000000000000000/local/local-lite-00000000000000000000000000000000.save.tmp.00000000000000000000000000000000').Length -gt 240) { throw 'DATA_ROOT_TOO_LONG' }
New-Item -ItemType Directory -Path $root,$data | Out-Null
Add-Type -TypeDefinition @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class V3CaptureShortPath {
 [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern uint GetShortPathName(string path, StringBuilder result, uint length);
}
"@
$shortData = New-Object Text.StringBuilder 32768
$shortLength = [V3CaptureShortPath]::GetShortPathName($data, $shortData, [uint32]$shortData.Capacity)
if ($shortLength -eq 0 -or $shortLength -ge $shortData.Capacity) { throw 'DATA_SHORT_PATH_UNAVAILABLE' }
$dataArgument = $shortData.ToString()
$timer = [Diagnostics.Stopwatch]::StartNew(); $last = -30; $held = $false; $player = $null; $worker = $null; $status = 'FAIL'
$cleanupReserveMs = [Math]::Min(15000, [Math]::Max(250, [int]($TotalTimeoutSeconds * 100)))
$workDeadlineMs = [Math]::Max(1, $TotalTimeoutSeconds * 1000 - $cleanupReserveMs)
$mutex = New-Object Threading.Mutex($false, 'Local\MahjongV5P45UnityValidation')
function Write-Stage([string]$text) { $line = '{0},{1},{2}' -f [DateTimeOffset]::UtcNow.ToString('o'),$timer.ElapsedMilliseconds,$text; Add-Content -Encoding UTF8 -LiteralPath $log -Value $line; Write-Host $line }
function Check-Boundary {
    if ($CancelFile -and (Test-Path -LiteralPath $CancelFile)) { throw 'CANCEL_REQUESTED' }
    if ($timer.ElapsedMilliseconds -ge $workDeadlineMs) { throw 'TOTAL_TIMEOUT' }
    if ($timer.Elapsed.TotalSeconds -ge ($last + 30)) { $script:last = [int]$timer.Elapsed.TotalSeconds; Write-Stage 'HEARTBEAT' }
}
function Stop-Owned($proc) {
    if ($null -eq $proc) { return }; $proc.Refresh(); if ($proc.HasExited) { return }
    [void]$proc.CloseMainWindow()
    $remaining = [int][Math]::Max(0, ($TotalTimeoutSeconds * 1000) - $timer.ElapsedMilliseconds)
    if ($remaining -gt 0 -and $proc.WaitForExit([Math]::Min(5000, $remaining))) { return }
    $proc.Kill()
    $remaining = [int][Math]::Max(0, ($TotalTimeoutSeconds * 1000) - $timer.ElapsedMilliseconds)
    if (-not $proc.WaitForExit($remaining)) { throw 'OWNED_PROCESS_DID_NOT_STOP' }
}
try {
    while (-not $held) { Check-Boundary; try { $held = $mutex.WaitOne(250) } catch [Threading.AbandonedMutexException] { $held = $true } }
    Write-Stage 'MUTEX_ACQUIRED'
    Write-Stage ('DATA_PATH ' + $dataArgument)
    $args = @('-smoke-data', ('"' + $dataArgument + '"'), '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720', '-logFile', ('"' + $playerLog + '"'))
    $player = Start-Process -FilePath $exe -ArgumentList $args -PassThru -WindowStyle Normal
    Write-Stage ('PLAYER_STARTED pid=' + $player.Id)
    while ($player.MainWindowHandle -eq [IntPtr]::Zero) { Check-Boundary; $player.Refresh(); if ($player.HasExited) { throw 'PLAYER_EXITED_BEFORE_WINDOW' }; Start-Sleep -Milliseconds 200 }
    if ($StartCaptureFile) {
        Write-Stage 'WAIT_CAPTURE_TRIGGER'
        while (-not (Test-Path -LiteralPath $StartCaptureFile)) { Check-Boundary; $player.Refresh(); if ($player.HasExited) { throw 'PLAYER_EXITED_BEFORE_CAPTURE' }; Start-Sleep -Milliseconds 200 }
    }
    $workerArgs = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"' + $PSCommandPath + '"'),'-CaptureWorker','-OwnedPid',$player.Id,'-PlayerExe',('"' + $exe + '"'),'-EvidenceRoot',('"' + $root + '"'),'-CaptureSeconds',$CaptureSeconds)
    $worker = Start-Process -FilePath 'powershell.exe' -ArgumentList $workerArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $root 'capture.stdout') -RedirectStandardError (Join-Path $root 'capture.stderr')
    $workerHandle = $worker.Handle # retain the native process handle until its exit status is read
    while (-not $worker.HasExited) { Check-Boundary; $worker.Refresh(); $player.Refresh(); if ($player.HasExited) { throw 'PLAYER_EXITED_DURING_CAPTURE' }; Start-Sleep -Milliseconds 200 }
    # Reap the already-exited child before reading ExitCode on Windows PowerShell.
    $worker.WaitForExit()
    if ($worker.ExitCode -ne 0) { throw ('CAPTURE_EXIT_' + $worker.ExitCode) }
    Write-Stage 'CAPTURE_FINISHED_WAIT_FOR_PLAYER_EXIT'
    while (-not $player.HasExited) { Check-Boundary; $player.Refresh(); Start-Sleep -Milliseconds 200 }
    Write-Stage ('PLAYER_EXIT_' + $player.ExitCode); if ($player.ExitCode -ne 0) { throw 'PLAYER_NONZERO_EXIT' }
    $status = 'CAPTURED_REQUIRES_REVIEW'
} catch { Write-Stage ('FAIL ' + $_.Exception.Message) } finally {
    try { Stop-Owned $worker; Stop-Owned $player } catch { Write-Stage ('CLEANUP_FAIL ' + $_.Exception.Message); $status = 'CLEANUP_FAILED' }
    if ($held) { $mutex.ReleaseMutex() }; $mutex.Dispose()
    Write-Stage ('FINISH ' + $status)
}
if ($status -ne 'CAPTURED_REQUIRES_REVIEW') { exit 1 }
