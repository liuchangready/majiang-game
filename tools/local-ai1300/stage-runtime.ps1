# Dot-source this file; the caller owns the destination and evidence lifecycle.
function Copy-Ai1300Runtime([string]$Source, [string]$Destination, [string]$EncoderPath) {
    $ErrorActionPreference = 'Stop'
    if (Test-Path -LiteralPath $Destination) { throw 'Runtime destination must be new.' }
    $roots = @('numpy','numpy.libs','numpy-2.2.6.dist-info','onnxruntime','onnxruntime-1.23.2.dist-info')
    $files = @('python.exe','python3.dll','python312.dll','python312.zip','python312._pth',
        'vcruntime140.dll','vcruntime140_1.dll','libcrypto-3.dll','libffi-8.dll','libssl-3.dll',
        'sqlite3.dll','LICENSE.txt','libriichi.pyd','pyexpat.pyd','select.pyd','unicodedata.pyd',
        'winsound.pyd','_asyncio.pyd','_bz2.pyd','_ctypes.pyd','_decimal.pyd','_elementtree.pyd',
        '_hashlib.pyd','_lzma.pyd','_msi.pyd','_multiprocessing.pyd','_overlapped.pyd','_queue.pyd',
        '_socket.pyd','_sqlite3.pyd','_ssl.pyd','_uuid.pyd','_wmi.pyd','_zoneinfo.pyd')
    foreach ($name in $roots + $files) {
        $sourceItem = if ($name -eq 'libriichi.pyd' -and $EncoderPath) { $EncoderPath } else { Join-Path $Source $name }
        if (-not (Test-Path -LiteralPath $sourceItem)) { throw "Required runtime input missing: $name" }
    }
    $null = New-Item -ItemType Directory -Path $Destination
    foreach ($name in $roots + $files) {
        $sourceItem = if ($name -eq 'libriichi.pyd' -and $EncoderPath) { $EncoderPath } else { Join-Path $Source $name }
        Copy-Item -LiteralPath $sourceItem -Destination (Join-Path $Destination $name) -Recurse
    }
    $sourceRoot = [IO.Path]::GetFullPath($Source).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $destRoot = [IO.Path]::GetFullPath($Destination).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $records = New-Object 'System.Collections.Generic.List[object]'
    $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds(30)
    foreach ($copied in Get-ChildItem -LiteralPath $Destination -File -Recurse) {
        $relative = $copied.FullName.Substring($destRoot.Length)
        $original = if ($relative -eq 'libriichi.pyd' -and $EncoderPath) { $EncoderPath } else { Join-Path $sourceRoot $relative }
        $expected = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash.ToLowerInvariant()
        $actual = (Get-FileHash -LiteralPath $copied.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw 'A copied runtime file differs from its source.' }
        $records.Add([ordered]@{ path=$relative; bytes=$copied.Length; sha256=$actual })
        if ([DateTimeOffset]::UtcNow -ge $nextHeartbeat) {
            Write-Host "HEARTBEAT stage=PACKAGE_AI_RUNTIME verifiedFiles=$($records.Count)"
            $nextHeartbeat = [DateTimeOffset]::UtcNow.AddSeconds(30)
        }
    }
    return ,$records.ToArray()
}
