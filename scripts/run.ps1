param([switch]$Demo)
. (Join-Path $PSScriptRoot 'common.ps1')
$runArguments = @('run', '--project', (Join-Path $TokenGaugeRoot 'src\TokenGauge\TokenGauge.csproj'), '--')
if ($Demo) { $runArguments += '--demo' }
Invoke-TokenGaugeDotnet -Arguments $runArguments
