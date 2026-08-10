#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
# predecessor regression gates: node "$ROOT/eng/validate-stage117118.mjs" -> node "$ROOT/eng/validate-stage115116.mjs"
node "$ROOT/eng/validate-stage118-control.mjs"
dotnet workload restore "$ROOT/Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj"
dotnet publish "$ROOT/Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj" -c Release -p:Avalonia2DBrowserProduction=true "$@"
