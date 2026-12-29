#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
if [[ "${1:-}" == "--universal" ]]; then
    work=$(mktemp -d "$PWD/.build/universal.XXXXXXXX")
    minimum=$(plutil -extract LSMinimumSystemVersion raw Info.plist)
    for arch in arm64 x86_64; do
        swiftc -target "$arch-apple-macos$minimum" -module-name DuoLink -parse-as-library \
            -O -whole-module-optimization -module-cache-path "$PWD/.build/localcache" \
            Sources/DuoLink/*.swift -o "$work/$arch"
    done
    lipo -create "$work/arm64" "$work/x86_64" -output "$work/DuoLink"
    binary="$work/DuoLink"
else
    swift build -c release
    binary=.build/release/DuoLink
fi
app="$PWD/dist/DuoLink.app"
if [[ -e "$app" ]]; then app="$PWD/dist/DuoLink-$(date +%Y%m%d-%H%M%S).app"; fi
mkdir -p "$app/Contents/"{MacOS,Resources}
icons=$(mktemp -d "$PWD/.build/icons.XXXXXXXX")/DuoLink.iconset
mkdir "$icons"
for i in 16 32 128 256 512; do
    sips -z "$i" "$i" 视觉稿-v2/DuoLink.png --out "$icons/icon_${i}x${i}.png" >/dev/null
    sips -z $((i*2)) $((i*2)) 视觉稿-v2/DuoLink.png --out "$icons/icon_${i}x${i}@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/DuoLink.icns"
cp -R Resources/en.lproj Resources/zh-Hans.lproj "$app/Contents/Resources/"
cp Info.plist "$app/Contents/"
cp LICENSE "$app/Contents/Resources/"
# Strip local debug paths from the packaged copy before signing.
strip -S -x -o "$app/Contents/MacOS/DuoLink" "$binary"
if LC_ALL=C grep -aq '/Users/' "$app/Contents/MacOS/DuoLink"; then
    echo "App contains a local user path" >&2
    exit 1
fi
plutil -lint "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify --all-architectures --strict --verbose=2 "$app"
echo "$app"
