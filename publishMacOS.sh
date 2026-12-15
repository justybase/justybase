#!/usr/bin/env bash
set -euo pipefail

VERSION=""
RID=""
OUTPUT_ROOT="artifacts"
for arg in "$@"; do
  if [[ -z "$VERSION" ]]; then
    VERSION="$arg"
  elif [[ -z "$RID" ]]; then
    RID="$arg"
  else
    OUTPUT_ROOT="$arg"
  fi
done
if [[ -z "$VERSION" || -z "$RID" ]]; then
  echo "Usage: ./publishMacOS.sh <version> <osx-arm64|osx-x64> [output-root]" >&2
  exit 1
fi
case "$RID" in
  osx-arm64) ARCH="arm64" ;;
  osx-x64) ARCH="x64" ;;
  *) echo "Unsupported macOS RID: $RID" >&2; exit 1 ;;
esac
command -v dotnet >/dev/null || { echo "dotnet is required" >&2; exit 1; }
command -v zip >/dev/null || { echo "zip is required" >&2; exit 1; }

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$ROOT/source/JustyBase/JustyBase.csproj"
# One shipping build: all engines and AI/FIM are compiled in, heavy drivers are
# installed on demand as driver-host extensions.
SELF_CONTAINED_VARIANT="self-contained"
PLUGIN_FLAGS=(-p:EnableDb2Plugin=true -p:EnableAccessPlugin=true -p:EnablePostgresPlugin=true -p:EnableOraclePlugin=true -p:EnableMySqlPlugin=true -p:EnableMssqlPlugin=true -p:EnableDuckDbPlugin=true -p:EnableExcelPlugin=true -p:EnableAi=true)
PUBLISH_DIR="$ROOT/$OUTPUT_ROOT/work/$RID"
ZIP_PATH="$ROOT/$OUTPUT_ROOT/JustyBase-${VERSION}-macos-${ARCH}-${SELF_CONTAINED_VARIANT}.zip"

rm -rf "$PUBLISH_DIR"
mkdir -p "$PUBLISH_DIR" "$(dirname "$ZIP_PATH")"
dotnet publish "$PROJECT" -r "$RID" -c Release -f net11.0 \
  "${PLUGIN_FLAGS[@]}" -p:PublishAot=false \
  -p:CopilotSkipCliDownload=true \
  -p:PublishReadyToRun=true -p:PublishTrimmed=false \
  --self-contained true -p:DebugType=None -p:DebugSymbols=false \
  -p:UseSharedCompilation=false \
  -p:Version="$VERSION" -o "$PUBLISH_DIR"
RUNTIMES_DIR="$PUBLISH_DIR/runtimes"
if [[ -d "$RUNTIMES_DIR" ]]; then
  find "$RUNTIMES_DIR" -mindepth 1 -maxdepth 1 -type d ! -name "$RID" -exec rm -rf {} +
fi
find "$PUBLISH_DIR" -type f \( -name '*.pdb' -o -name '*.dbg' \) -delete
# XML documentation files are IntelliSense-only; identify them by the <doc> root element.
find "$PUBLISH_DIR" -type f -name '*.xml' -exec sh -c '
  for f do
    if head -n 2 "$f" | grep -q "<doc"; then rm -f "$f"; fi
  done
' sh {} +
(cd "$PUBLISH_DIR" && zip -q -r "$ZIP_PATH" .)
test -s "$ZIP_PATH"
echo "Created $ZIP_PATH"
