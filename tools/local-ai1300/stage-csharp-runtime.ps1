# Local Lite Windows x64. Keep managed plugins under the shared-plugin provenance guard.
$script:Ai1300ModelSha = '9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0'
$script:Ai1300Native = [ordered]@{
    'onnxruntime.dll' = 'dec964ab1ee36cc9b0ae247d13b376627992fc57dec0454354017ab8fd84f1ea'
    'onnxruntime_providers_shared.dll' = 'a2b3a50956aa75a9879c8472bc7df4f7a8072bcd2db19a1b7d988e7688f293ef'
}

function Assert-Ai1300Hash([string]$Path, [string]$Expected) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "Missing or mismatched Local1300 file: $Path"
    }
}

function Assert-Ai1300CSharpPlayer([string]$Player) {
    $forbidden = Get-ChildItem -LiteralPath $Player -Recurse -Force |
        Where-Object { $_.Name -match '^(python|libpython|libriichi|numpy|mortal_ini|encoder-source|rustc|cargo\.|libstd-)|\.(py|pyc|pyo|pyd|rs|rlib)$' } |
        Select-Object -First 1
    if ($forbidden) { throw "Unexpected legacy runtime: $($forbidden.FullName)" }
    $root = Join-Path $Player 'Mahjong_Data/StreamingAssets/LocalAi1300'
    Assert-Ai1300Hash (Join-Path $root 'model.onnx') $script:Ai1300ModelSha
    foreach ($name in $script:Ai1300Native.Keys) {
        Assert-Ai1300Hash (Join-Path $Player $name) $script:Ai1300Native[$name]
    }
    $files = @('Mahjong.Ai.dll','Mahjong.Ai.Onnx.dll','Mahjong.LocalHost.dll','Microsoft.ML.OnnxRuntime.dll')
    foreach ($name in $files) {
        if (!(Test-Path -LiteralPath (Join-Path $Player "Mahjong_Data/Managed/$name") -PathType Leaf)) {
            throw "Missing Local1300 managed assembly: $name"
        }
    }
    foreach ($name in @('onnxruntime.txt','onnxruntime-third-party.txt','NOTICES.md')) {
        if (!(Test-Path -LiteralPath (Join-Path $root "licenses/$name") -PathType Leaf)) { throw "Missing notice: $name" }
    }
}

function Copy-Ai1300CSharpRuntime([string]$Repo, [string]$Player, [string]$Model) {
    $assets = Get-Content -Raw -LiteralPath (Join-Path $Repo 'dotnet/src/Mahjong.Ai.Onnx/obj/project.assets.json') | ConvertFrom-Json
    $package = $assets.libraries.'Microsoft.ML.OnnxRuntime/1.23.2'
    if (!$package) { throw 'Expected restored ONNX Runtime 1.23.2.' }
    $ort = $null
    foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
        $path = Join-Path $cache $package.path
        if (Test-Path -LiteralPath $path -PathType Container) { $ort = $path; break }
    }
    if (!$ort) { throw 'Restored ONNX Runtime package not found.' }
    $root = Join-Path $Player 'Mahjong_Data/StreamingAssets/LocalAi1300'
    if (Test-Path -LiteralPath $root) { throw 'Local AI package path already exists.' }
    $licenses = Join-Path $root 'licenses'
    $null = New-Item -ItemType Directory -Path $licenses
    Copy-Item -LiteralPath $Model -Destination (Join-Path $root 'model.onnx')
    foreach ($name in $script:Ai1300Native.Keys) {
        $source = Join-Path $ort "runtimes/win-x64/native/$name"
        Assert-Ai1300Hash $source $script:Ai1300Native[$name]
        if (Test-Path -LiteralPath (Join-Path $Player $name)) { throw "Native runtime already present: $name" }
        Copy-Item -LiteralPath $source -Destination $Player
    }
    Copy-Item -LiteralPath (Join-Path $ort 'LICENSE') -Destination (Join-Path $licenses 'onnxruntime.txt')
    Copy-Item -LiteralPath (Join-Path $ort 'ThirdPartyNotices.txt') -Destination (Join-Path $licenses 'onnxruntime-third-party.txt')
    Copy-Item -LiteralPath (Join-Path $Repo 'tools/local-ai1300/CSHARP_NOTICES.md') -Destination (Join-Path $licenses 'NOTICES.md')
    Assert-Ai1300CSharpPlayer $Player
    $hashes = [ordered]@{}
    foreach ($name in @('Mahjong.Ai.dll','Mahjong.Ai.Onnx.dll','Mahjong.LocalHost.dll','Microsoft.ML.OnnxRuntime.dll')) {
        $hashes[$name] = (Get-FileHash -LiteralPath (Join-Path $Player "Mahjong_Data/Managed/$name") -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    return [ordered]@{ encoder='Local1300V4-CSharp'; modelSha256=$script:Ai1300ModelSha; managed=$hashes;
        runtime='Microsoft.ML.OnnxRuntime/1.23.2'; native=$script:Ai1300Native }
}
