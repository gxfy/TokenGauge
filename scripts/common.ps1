$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$TokenGaugeRoot = Split-Path $PSScriptRoot -Parent
function Get-TokenGaugeDotnet {
    $candidate = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($candidate -and (& $candidate.Source --list-sdks)) { return $candidate.Source }
    $localSdk = Join-Path $env:LOCALAPPDATA 'TokenGauge.Build\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { return $localSdk }
    throw '未找到 .NET 10 SDK。请安装 SDK 后重试；只有 Runtime 不能编译。'
}
function Invoke-TokenGaugeDotnet {
    param([string[]]$Arguments)
    $dotnetPath = Get-TokenGaugeDotnet
    & $dotnetPath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet 执行失败，退出码 $LASTEXITCODE。" }
}
