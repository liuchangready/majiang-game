#requires -Version 5.1
param([string]$AiRoot=$PSScriptRoot,[int]$TimeoutSeconds=30)
$ErrorActionPreference='Stop'
$AiRoot=[IO.Path]::GetFullPath($AiRoot)
if($TimeoutSeconds -lt 1 -or $TimeoutSeconds -gt 60){throw 'TimeoutSeconds must be 1..60.'}
$python=Join-Path $AiRoot 'python/python.exe'; $encoder=Join-Path $AiRoot 'python/libriichi.pyd'
$worker=Join-Path $AiRoot 'worker.py'; $model=Join-Path $AiRoot 'model.onnx'
foreach($file in @($python,$encoder,$worker,$model)){if(-not(Test-Path -LiteralPath $file -PathType Leaf)){throw 'DEPENDENCY_MISSING'}}
$modelSha=(Get-FileHash -LiteralPath $model -Algorithm SHA256).Hash.ToLowerInvariant()
$encoderSha=(Get-FileHash -LiteralPath $encoder -Algorithm SHA256).Hash.ToLowerInvariant()
if($modelSha -ne '9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0'){throw 'MODEL_IDENTITY'}
if($encoderSha -ne '3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076'){throw 'ENCODER_IDENTITY'}
if($worker.Contains('"') -or $model.Contains('"')){throw 'INVALID_PATH'}
$s=New-Object Diagnostics.ProcessStartInfo;$s.FileName=$python;$s.Arguments="-B `"$worker`" `"$model`"";$s.WorkingDirectory=$AiRoot
$s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.RedirectStandardInput=$true;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
$s.EnvironmentVariables['PYTHONDONTWRITEBYTECODE']='1';$s.EnvironmentVariables['LOCAL_AI1300_EXPECT_ENCODER_SHA256']=$encoderSha
$p=New-Object Diagnostics.Process;$p.StartInfo=$s;$started=$false
try{
    if(-not $p.Start()){throw 'WORKER_START_FAILED'};$started=$true
    $err=$p.StandardError.ReadToEndAsync();$ready=$p.StandardOutput.ReadLineAsync()
    if(-not $ready.Wait($TimeoutSeconds*1000)){throw 'WORKER_START_TIMEOUT'}
    if(-not $ready.Result){throw 'WORKER_START_EOF'}
    $reply=$ready.Result | ConvertFrom-Json
    if($reply.status -ne 'ready' -or $reply.model_sha256 -ne $modelSha -or $reply.encoder_sha256 -ne $encoderSha -or $reply.python_bits -ne 64){throw 'WORKER_IDENTITY'}
    $p.StandardInput.Close()
    if(-not $p.WaitForExit(10000)){throw 'WORKER_EXIT_TIMEOUT'}
    $p.WaitForExit()
    if($p.ExitCode -ne 0){throw 'WORKER_EXIT_FAILED'}
    Write-Output "DEPENDENCIES_OK python_bits=64 model_sha256=$modelSha encoder_sha256=$encoderSha worker_exit=0"
}finally{
    if($started -and -not $p.HasExited){$p.Kill();$null=$p.WaitForExit(10000)}
    $p.Dispose()
}
