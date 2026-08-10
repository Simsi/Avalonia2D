#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
RUNTIME="${1:-win-x64}"
case "$RUNTIME" in win-x64|win-arm64) ;; *) echo "runtime must be win-x64 or win-arm64" >&2; exit 2;; esac
OUTPUT="${2:-$ROOT/artifacts/production/$RUNTIME}"
# predecessor regression gates: node "$ROOT/eng/validate-stage117118.mjs" -> node "$ROOT/eng/validate-stage115116.mjs"
node "$ROOT/eng/validate-stage118-control.mjs"
dotnet restore "$ROOT/Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj" -r "$RUNTIME"
dotnet publish "$ROOT/Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj" -c Release -r "$RUNTIME" --self-contained false --no-restore -p:Avalonia2DDesktopProduction=true -o "$OUTPUT"
echo "Production desktop demo published to $OUTPUT"
