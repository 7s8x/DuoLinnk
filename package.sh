#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
if [[ "${1:-}" == "--universal" ]]; then
    work=$(mktemp -d "$PWD/.build/universal.XXXXXXXX")
    minimum=$(plutil -extract LSMinimumSystemVersion raw Info.plist)
    for arch in arm64 x86_64; do
        swiftc -target "$arch-apple-macos$minimum" -module-name DuoLinnk -parse-as-library \
            -O -whole-module-optimization -module-cache-path "$PWD/.build/localcache" \
            Sources/DuoLinnk/*.swift -o "$work/$arch"
    done
    lipo -create "$work/arm64" "$work/x86_64" -output "$work/DuoLinnk"
    binary="$work/DuoLinnk"
else
    swift build -c release
    binary=.build/release/DuoLinnk
fi
app="$PWD/dist/DuoLinnk.app"
if [[ -e "$app" ]]; then app="$PWD/dist/DuoLinnk-$(date +%Y%m%d-%H%M%S).app"; fi
mkdir -p "$app/Contents/"{MacOS,Resources}
# Keep the size-specific artwork in the approved multi-resolution icon.
cp -X Artwork/DuoLinnk{.icns,-Mark.png,-Compact.png} "$app/Contents/Resources/"
cp -R Resources/en.lproj Resources/zh-Hans.lproj "$app/Contents/Resources/"
cp Info.plist "$app/Contents/"
cp LICENSE PRIVACY.md "$app/Contents/Resources/"
# Strip local debug paths from the packaged copy before signing.
strip -S -x -o "$app/Contents/MacOS/DuoLinnk" "$binary"
if LC_ALL=C grep -aq '/Users/' "$app/Contents/MacOS/DuoLinnk"; then
    echo "App contains a local user path" >&2
    exit 1
fi
plutil -lint "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify --all-architectures --strict --verbose=2 "$app"
echo "$app"
