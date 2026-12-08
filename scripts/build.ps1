. (Join-Path $PSScriptRoot 'common.ps1')
Invoke-TokenGaugeDotnet -Arguments @('build', (Join-Path $TokenGaugeRoot 'TokenGauge.slnx'), '-c', 'Debug', '--nologo')
