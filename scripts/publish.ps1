. (Join-Path $PSScriptRoot 'common.ps1')
$artifactsDirectory = Join-Path $TokenGaugeRoot 'artifacts'
if (-not (Test-Path -LiteralPath $artifactsDirectory)) { New-Item -ItemType Directory -Path $artifactsDirectory | Out-Null }
$resolvedArtifacts = (Resolve-Path -LiteralPath $artifactsDirectory).Path
$outputDirectory = Join-Path $resolvedArtifacts 'TokenGauge'
if (-not (Test-Path -LiteralPath $outputDirectory)) { New-Item -ItemType Directory -Path $outputDirectory | Out-Null }
$resolvedOutput = (Resolve-Path -LiteralPath $outputDirectory).Path
$artifactsPrefix = $resolvedArtifacts.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedOutput.StartsWith($artifactsPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { throw '发布目录不在 artifacts 内，停止清理。' }

# 仅清理便携目录，保留安装包、更新清单与归档。
foreach ($folder in @($resolvedArtifacts, $resolvedOutput)) {
    if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "发布目录不能是链接：$folder"
    }
}
$outputPrefix = $resolvedOutput.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$existing = @(Get-ChildItem -LiteralPath $resolvedOutput -Force)
foreach ($item in $existing) {
    if (-not $item.FullName.StartsWith($outputPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "清理目标路径无效：$($item.FullName)"
    }
}
foreach ($item in $existing) {
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}

Invoke-TokenGaugeDotnet -Arguments @('publish', (Join-Path $TokenGaugeRoot 'src\TokenGauge\TokenGauge.csproj'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:DebugType=none', '-p:DebugSymbols=false', '--nologo', '-o', $outputDirectory)
$noticeText = Get-Content -LiteralPath (Join-Path $TokenGaugeRoot 'THIRD_PARTY_NOTICES.md') -Raw -Encoding UTF8
$noticeText = $noticeText.Replace('(docs/licenses/', '(licenses/').Replace('[技能评估](docs/references/ui-skills.md)', '仓库 docs/references/ui-skills.md')
$noticeText = $noticeText.Replace('[每日积分参考](docs/references/desktop-credits.md)', '仓库 docs/references/desktop-credits.md')
Set-Content -LiteralPath (Join-Path $outputDirectory 'THIRD_PARTY_NOTICES.md') -Value $noticeText -Encoding utf8
Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'LICENSE') -Destination $outputDirectory -Force
Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'docs\使用说明.md') -Destination $outputDirectory -Force
Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'docs\licenses') -Destination $outputDirectory -Recurse -Force
Get-ChildItem -LiteralPath $outputDirectory -Filter 'Microsoft.Web.WebView2*.xml' -File -Force | ForEach-Object { [IO.File]::Delete($_.FullName) }
Get-FileHash -LiteralPath (Join-Path $outputDirectory 'TokenGauge.exe') -Algorithm SHA256
