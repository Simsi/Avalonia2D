$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
# predecessor regression gates: node (Join-Path $Root 'eng/validate-stage117118.mjs') -> node (Join-Path $Root 'eng/validate-stage115116.mjs')
node (Join-Path $Root 'eng/validate-stage118-control.mjs')
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    dotnet test (Join-Path $Root 'tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj') -c Release
    dotnet build (Join-Path $Root 'Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj') -c Release
    dotnet build (Join-Path $Root 'Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj') -c Release
} else {
    Write-Warning 'dotnet SDK not found; managed build/test skipped after static and JavaScript validation.'
}
