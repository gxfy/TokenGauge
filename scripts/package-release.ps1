param(
    [string]$Notes = '',
    [string]$NotesFile = '',
    [string]$MinUpgradeFrom = '',
    [string]$MakensisPath = '',
    [string]$OutputDirectory = ''
)

. (Join-Path $PSScriptRoot 'common.ps1')

function Resolve-TokenGaugeMakensis([string]$ExplicitPath) {
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (Test-Path -LiteralPath $ExplicitPath) { return (Resolve-Path -LiteralPath $ExplicitPath).Path }
        throw "指定的 makensis.exe 不存在：$ExplicitPath"
    }
    $cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    if (-not [string]::IsNullOrWhiteSpace($env:NSIS_HOME)) {
        $compiler = Join-Path $env:NSIS_HOME 'makensis.exe'
        if (Test-Path -LiteralPath $compiler -PathType Leaf) { return (Resolve-Path -LiteralPath $compiler).Path }
        throw "NSIS_HOME 中未找到 makensis.exe：$compiler"
    }
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'),
        (Join-Path $env:ProgramFiles 'NSIS\makensis.exe'),
        (Join-Path $env:LOCALAPPDATA 'TokenGauge.Build\nsis\makensis.exe')
    )
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    throw '未找到 NSIS 编译器（makensis.exe）。请先安装 NSIS 或通过 -MakensisPath 指定路径。'
}

function Get-TokenGaugeProjectVersion([string]$CsprojPath) {
    [xml]$proj = Get-Content -LiteralPath $CsprojPath -Raw -Encoding UTF8
    $versionNode = $proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($versionNode)) {
        throw "无法从 $CsprojPath 读取 <Version>。"
    }
    return $versionNode.Trim()
}

function ConvertTo-FourPartNumericVersion([string]$VersionText) {
    $core = ($VersionText -replace '^[vV]', '').Split('-')[0].Split('+')[0]
    $parts = @($core.Split('.') | ForEach-Object { [int]$_ })
    while ($parts.Count -lt 4) { $parts += 0 }
    return ($parts[0..3] -join '.')
}

$csprojPath = Join-Path $TokenGaugeRoot 'src\TokenGauge\TokenGauge.csproj'
$version = Get-TokenGaugeProjectVersion $csprojPath
$viVersion = ConvertTo-FourPartNumericVersion $version
$makensis = Resolve-TokenGaugeMakensis $MakensisPath
$nsiScript = Join-Path $TokenGaugeRoot 'scripts\installer\windows\TokenGauge.nsi'
$iconFile = Join-Path $TokenGaugeRoot 'src\TokenGauge\Assets\TokenGauge.ico'

if (-not (Test-Path -LiteralPath $nsiScript)) { throw "未找到 NSIS 脚本：$nsiScript" }
if (-not (Test-Path -LiteralPath $iconFile)) { throw "未找到应用图标：$iconFile" }

$blobUrl = 'https://ghcr.io/v2/gxfy/tokengauge/blobs/sha256:'

$notesText = $Notes
if (-not [string]::IsNullOrWhiteSpace($NotesFile)) {
    if (-not (Test-Path -LiteralPath $NotesFile)) { throw "未找到更新说明文件：$NotesFile" }
    $notesText = Get-Content -LiteralPath $NotesFile -Raw -Encoding UTF8
}
if ([string]::IsNullOrWhiteSpace($notesText)) {
    $notesText = "TokenGauge $version 正式版安装包与便携包。"
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $artifactsDir = Join-Path $TokenGaugeRoot 'artifacts'
    if (-not (Test-Path -LiteralPath $artifactsDir)) { New-Item -ItemType Directory -Path $artifactsDir | Out-Null }
    $OutputDirectory = Join-Path $artifactsDir 'release'
}
if (-not (Test-Path -LiteralPath $OutputDirectory)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}
$resolvedOutput = (Resolve-Path -LiteralPath $OutputDirectory).Path

# 独立临时暂存目录，不触碰 artifacts\TokenGauge 中可能正在运行的程序
$stageDir = Join-Path $env:TEMP ("TokenGauge-release-stage-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

try {
    Write-Host "==> 发布 TokenGauge $version (win-x64 自包含单文件)..."
    Invoke-TokenGaugeDotnet -Arguments @(
        'publish', $csprojPath,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '--nologo',
        '-o', $stageDir
    )

    $noticeText = Get-Content -LiteralPath (Join-Path $TokenGaugeRoot 'THIRD_PARTY_NOTICES.md') -Raw -Encoding UTF8
    $noticeText = $noticeText.Replace('(docs/licenses/', '(licenses/').Replace('[技能评估](docs/references/ui-skills.md)', '仓库 docs/references/ui-skills.md')
    $noticeText = $noticeText.Replace('[每日积分参考](docs/references/desktop-credits.md)', '仓库 docs/references/desktop-credits.md')
    Set-Content -LiteralPath (Join-Path $stageDir 'THIRD_PARTY_NOTICES.md') -Value $noticeText -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'LICENSE') -Destination $stageDir -Force
    Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'docs\使用说明.md') -Destination $stageDir -Force
    Copy-Item -LiteralPath (Join-Path $TokenGaugeRoot 'docs\licenses') -Destination $stageDir -Recurse -Force
    Get-ChildItem -LiteralPath $stageDir -Filter 'Microsoft.Web.WebView2*.xml' -File -Force | ForEach-Object { [IO.File]::Delete($_.FullName) }

    $setupName = "TokenGauge-$version-windows-x64-setup.exe"
    $zipName = "TokenGauge-$version-windows-x64.zip"
    $setupPath = Join-Path $resolvedOutput $setupName
    $zipPath = Join-Path $resolvedOutput $zipName
    $checksumsPath = Join-Path $resolvedOutput 'SHA256SUMS.txt'
    $manifestPath = Join-Path $resolvedOutput 'latest.json'

    foreach ($old in @($setupPath, $zipPath, $checksumsPath, $manifestPath)) {
        if (Test-Path -LiteralPath $old) { [IO.File]::Delete($old) }
    }

    Write-Host "==> 生成便携包 $zipName..."
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "==> 编译 NSIS 安装包 $setupName..."
    & $makensis '/V3' "/DAPP_VERSION=$version" "/DAPP_VI_VERSION=$viVersion" "/DSOURCE_DIR=$stageDir" "/DICON_FILE=$iconFile" "/DOUTPUT_FILE=$setupPath" $nsiScript
    if ($LASTEXITCODE -ne 0) {
        throw "makensis 编译安装包失败，退出码 $LASTEXITCODE。"
    }

    $setupHash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $setupSize = (Get-Item -LiteralPath $setupPath).Length
    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipSize = (Get-Item -LiteralPath $zipPath).Length
    $publishedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $checksumsContent = "$setupHash  $setupName`n$zipHash  $zipName`n"
    [System.IO.File]::WriteAllText($checksumsPath, $checksumsContent, $utf8NoBom)

    $manifestObject = [ordered]@{
        version = $version
        publishedAt = $publishedAt
        notes = $notesText.Trim()
        minUpgradeFrom = $MinUpgradeFrom.Trim()
        assets = @(
            [ordered]@{
                name = $setupName
                platform = 'windows-x64'
                kind = 'installer'
                url = "$blobUrl$setupHash"
                size = $setupSize
                sha256 = $setupHash
            },
            [ordered]@{
                name = $zipName
                platform = 'windows-x64'
                kind = 'portable'
                url = "$blobUrl$zipHash"
                size = $zipSize
                sha256 = $zipHash
            }
        )
    }
    $manifestJson = ($manifestObject | ConvertTo-Json -Depth 6) + "`n"
    [System.IO.File]::WriteAllText($manifestPath, $manifestJson, $utf8NoBom)

    Write-Host ''
    Write-Host "发布产物已生成到：$resolvedOutput"
    Write-Host "  安装包：$setupName ($setupSize bytes)"
    Write-Host "    SHA256: $setupHash"
    Write-Host "  便携包：$zipName ($zipSize bytes)"
    Write-Host "    SHA256: $zipHash"
    Write-Host '  校验单：SHA256SUMS.txt'
    Write-Host '  清单：  latest.json'
    Write-Host ''
    Write-Host '使用 GitHub Actions 的 Publish update package 工作流发布更新包。'

}
finally {
    if (Test-Path -LiteralPath $stageDir) {
        [IO.Directory]::Delete($stageDir, $true)
    }
}
