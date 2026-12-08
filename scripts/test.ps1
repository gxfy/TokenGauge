param([switch]$Windows)
. (Join-Path $PSScriptRoot 'common.ps1')
Invoke-TokenGaugeDotnet -Arguments @('test', (Join-Path $TokenGaugeRoot 'tests\TokenGauge.Core.Tests\TokenGauge.Core.Tests.csproj'), '--nologo')
if ($Windows) {
    Invoke-TokenGaugeDotnet -Arguments @('test', (Join-Path $TokenGaugeRoot 'tests\TokenGauge.Windows.Tests\TokenGauge.Windows.Tests.csproj'), '--nologo')
}
