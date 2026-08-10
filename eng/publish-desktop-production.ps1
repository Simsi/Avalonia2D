param(
    [ValidateSet('win-x64','win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$Output = ''
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if ([string]::IsNullOrWhiteSpace($Output)) { $Output = Join-Path $Root "artifacts/production/$Runtime" }
# predecessor regression gates: node (Join-Path $Root 'eng/validate-stage117118.mjs') -> node (Join-Path $Root 'eng/validate-stage115116.mjs')
node (Join-Path $Root 'eng/validate-stage118-control.mjs')
dotnet restore (Join-Path $Root 'Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj') -r $Runtime
dotnet publish (Join-Path $Root 'Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj') -c Release -r $Runtime --self-contained false --no-restore -p:Avalonia2DDesktopProduction=true -o $Output
Write-Host "Production desktop demo published to $Output"
