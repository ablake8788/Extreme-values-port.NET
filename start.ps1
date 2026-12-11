# Starts Titanium Analytics (.NET) on http://127.0.0.1:5200 and opens it.
# First run: builds the Angular app (needs Node.js 22.12+) if it is not built yet.
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
if (-not (Test-Path "src\TitaniumAnalytics.Web\wwwroot\ui\index.html")) {
    if (Get-Command npm -ErrorAction SilentlyContinue) {
        Push-Location src\titanium-analytics-ui
        npm ci; npm run build
        Pop-Location
    } else {
        Write-Host "Node.js is not installed: the original page is shown instead of the Angular app." -ForegroundColor Yellow
    }
}
Start-Process "http://127.0.0.1:5200"
dotnet run --project src\TitaniumAnalytics.Web -c Release
