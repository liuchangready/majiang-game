# Copy just the packaged inference dependencies. Never modify the input Player.
function Copy-Ai1300ProbeFixture([string]$PlayerDirectory, [string]$Fixture) {
    . (Join-Path $PSScriptRoot '../local-ai1300/stage-csharp-runtime.ps1')
    Assert-Ai1300CSharpPlayer $PlayerDirectory
    $managed=Join-Path $Fixture 'Mahjong_Data/Managed'
    $assets=Join-Path $Fixture 'Mahjong_Data/StreamingAssets'
    $null=New-Item -ItemType Directory -Path $managed,$assets
    foreach($dll in 'Mahjong.Ai.dll','Mahjong.LocalHost.dll','Mahjong.Ai.Onnx.dll','Microsoft.ML.OnnxRuntime.dll') {
        Copy-Item -LiteralPath (Join-Path $PlayerDirectory "Mahjong_Data/Managed/$dll") -Destination $managed
    }
    foreach($dll in $script:Ai1300Native.Keys) {
        Copy-Item -LiteralPath (Join-Path $PlayerDirectory $dll) -Destination $Fixture
    }
    Copy-Item -LiteralPath (Join-Path $PlayerDirectory 'Mahjong_Data/StreamingAssets/LocalAi1300') -Destination $assets -Recurse
    Copy-Item -LiteralPath (Join-Path (Split-Path $PlayerDirectory -Parent) 'runtime-inputs.json') -Destination (Split-Path $Fixture -Parent)
}
