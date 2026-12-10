# Builds, tests and publishes Titanium Analytics (.NET) to .\publish (a folder you can copy to a server).
param([switch]$SkipTests, [switch]$SkipAngular)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet build TitaniumAnalytics.sln -c Release
if (-not $SkipTests) {
    dotnet test tests\TitaniumAnalytics.Tests -c Release
    if (-not $SkipAngular) { Push-Location src\titanium-analytics-ui; npm ci; npm run test:ci; Pop-Location }
}
$skip = if ($SkipAngular) { "-p:SkipAngular=true" } else { "" }
dotnet publish src\TitaniumAnalytics.Web -c Release -o publish $skip
Copy-Item config.ini publish\ -Force
Write-Host "Published to $PSScriptRoot\publish  (put config.local.ini next to config.ini there)" -ForegroundColor Green
