#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
arch="${1:-$(uname -m)}"
case "$arch" in
  arm64|x86_64) targets=("$arch") ;;
  universal) targets=(arm64 x86_64) ;;
  *) echo "Usage: $0 [arm64|x86_64|universal]" >&2; exit 2 ;;
esac
[[ "$(uname -s)" == Darwin ]] || { echo 'Requires macOS and Xcode 15+.' >&2; exit 1; }
export MACOSX_DEPLOYMENT_TARGET=13.0
mkdir -p .build dist
stage=$(mktemp -d "$PWD/.build/bundle.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT
app="$stage/NanoSnip.app"
contents="$app/Contents"
binary="$contents/MacOS/NanoSnip"
mkdir -p "$contents/MacOS" "$contents/Resources" "$stage/AppIcon.iconset"
slices=()
for cpu in "${targets[@]}"; do
  flags=(-c release --arch "$cpu")
  swift build "${flags[@]}" --product NanoSnip
  path=$(swift build "${flags[@]}" --show-bin-path)
  slices+=("$path/NanoSnip")
done
if [[ "$arch" == universal ]]; then
  xcrun lipo -create "${slices[@]}" -output "$binary"
else
  cp "${slices[0]}" "$binary"
fi
chmod 755 "$binary"
xcrun lipo "$binary" -verify_arch "${targets[@]}"
cp Resources/Info.plist "$contents/Info.plist"
plutil -lint "$contents/Info.plist"
xcrun swift Tools/Icon.swift "$stage/AppIcon.iconset"
iconutil -c icns "$stage/AppIcon.iconset" -o "$contents/Resources/AppIcon.icns"
codesign --force --sign "${CODE_SIGN_IDENTITY:--}" "$app"
codesign --verify --strict "$app"
ditto -c -k --keepParent "$app" "$stage/NanoSnip-macos.zip"
rm -rf dist/NanoSnip.app
mv "$app" dist/
mv -f "$stage/NanoSnip-macos.zip" dist/
(cd dist && shasum -a 256 NanoSnip-macos.zip > SHA256SUMS.txt)
echo "Built dist/NanoSnip.app, dist/NanoSnip-macos.zip ($arch) and dist/SHA256SUMS.txt"
