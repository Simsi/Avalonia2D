$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
# predecessor regression gates: node (Join-Path $Root 'eng/validate-stage117118.mjs') -> node (Join-Path $Root 'eng/validate-stage115116.mjs')
node (Join-Path $Root 'eng/validate-stage118-control.mjs')
dotnet workload restore (Join-Path $Root 'Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj')
dotnet publish (Join-Path $Root 'Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj') -c Release -p:Avalonia2DBrowserProduction=true @args
