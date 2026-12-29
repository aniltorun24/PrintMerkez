$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$webRoot = Join-Path $root 'src/PrintMerkez.Web'
$app = Join-Path $root 'runtime/local/PrintMerkez.Web.exe'
$previousAspnet = $env:ASPNETCORE_ENVIRONMENT
$previousDotnet = $env:DOTNET_ENVIRONMENT
try {
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    & $app --contentRoot $webRoot --Maintenance:ConfigureLocalMail true
    if ($LASTEXITCODE -ne 0) { return }
} finally {
    $env:ASPNETCORE_ENVIRONMENT = $previousAspnet
    $env:DOTNET_ENVIRONMENT = $previousDotnet
}
& (Join-Path $PSScriptRoot 'stop-background.ps1')
& (Join-Path $PSScriptRoot 'start-background.ps1')
