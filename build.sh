#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
# predecessor regression gates: node "$ROOT/eng/validate-stage117118.mjs" -> node "$ROOT/eng/validate-stage115116.mjs"
node "$ROOT/eng/validate-stage118-control.mjs"
if command -v dotnet >/dev/null 2>&1; then
  dotnet test "$ROOT/tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj" -c Release
  dotnet build "$ROOT/Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj" -c Release
  dotnet build "$ROOT/Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj" -c Release
else
  echo "dotnet SDK not found; managed build/test skipped after static and JavaScript validation." >&2
fi
