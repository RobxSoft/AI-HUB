#!/usr/bin/env bash
# Builds AI Hub on macOS or Linux: dist/AIHub, plus "dist/AI Hub.app" on macOS.
# Needs the .NET 10 SDK (macOS: brew install --cask dotnet-sdk; Linux: your package manager or dotnet-install.sh).
#   ./build.sh                 build dist/AIHub (and the macOS app)
#   ./build.sh --out <path>    write the program somewhere else (update.sh builds dist/AIHub.next, then swaps it in)
#   ./build.sh --bundle-only   only refresh "dist/AI Hub.app" from dist/AIHub (macOS)
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
out=""
bundle_only=0
while [ $# -gt 0 ]; do
  case "$1" in
    --out) out="$2"; shift 2 ;;
    --bundle-only) bundle_only=1; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

make_bundle() {
  # A minimal .app around dist/AIHub so AI Hub opens from Finder and the Dock like any Mac app.
  [ "$(uname -s)" = "Darwin" ] || return 0
  local app="$root/dist/AI Hub.app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp -f "$root/dist/AIHub" "$app/Contents/MacOS/AIHub"
  chmod +x "$app/Contents/MacOS/AIHub"
  cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>AI Hub</string>
  <key>CFBundleDisplayName</key><string>AI Hub</string>
  <key>CFBundleIdentifier</key><string>com.aihub.desktop</string>
  <key>CFBundleExecutable</key><string>AIHub</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
  # a locally built program has no quarantine flag; an ad-hoc signature keeps Apple silicon happy after the copy
  if command -v codesign >/dev/null 2>&1; then codesign --force --deep --sign - "$app" >/dev/null 2>&1 || true; fi
  echo "Built $app"
}

if [ "$bundle_only" = 1 ]; then make_bundle; exit 0; fi

# the first dotnet that has a .NET 10 SDK (a runtime-only dotnet on PATH cannot build)
dotnet=""
seen=""
for c in "$(command -v dotnet 2>/dev/null || true)" "$HOME/.dotnet/dotnet" /usr/local/share/dotnet/dotnet /opt/homebrew/bin/dotnet /usr/share/dotnet/dotnet /usr/lib/dotnet/dotnet; do
  if [ -n "$c" ] && [ -x "$c" ]; then
    seen="$seen $c"
    if "$c" --list-sdks 2>/dev/null | awk -F. '$1 >= 10 { found = 1 } END { exit !found }'; then dotnet="$c"; break; fi
  fi
done
if [ -z "$dotnet" ]; then
  echo "The .NET 10 SDK was not found (checked:${seen:- nothing}). macOS: brew install --cask dotnet-sdk   Linux: https://learn.microsoft.com/dotnet/core/install/linux" >&2
  exit 1
fi

arch="$(uname -m)"
case "$(uname -s)" in
  Darwin) os=osx ;;
  Linux) os=linux ;;
  *) echo "Unsupported system: $(uname -s) (on Windows use build.ps1)" >&2; exit 1 ;;
esac
case "$arch" in
  arm64|aarch64) rid="$os-arm64" ;;
  *) rid="$os-x64" ;;
esac

pub="$root/obj/publish-$rid"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
"$dotnet" publish "$root/AIHub.csproj" -c Release -r "$rid" -o "$pub" --nologo -v quiet
[ -n "$out" ] || out="$root/dist/AIHub"
mkdir -p "$(dirname "$out")"
cp -f "$pub/AIHub" "$out"
chmod +x "$out"
echo "Built $out"
if [ "$out" = "$root/dist/AIHub" ]; then make_bundle; fi
