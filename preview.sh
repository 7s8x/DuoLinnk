#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
sed '/^@main struct DuoLinnkApp/,/^}/d' Sources/DuoLinnk/App.swift > .build/PreviewShell.swift
swiftc -parse-as-library -module-cache-path "$PWD/.build/localcache" .build/PreviewShell.swift Sources/DuoLinnk/{AppText,Preferences,Engine,CopyEngine,Incremental,Rsync,TransferStore,Storage,Scan,Maintenance,Store,Settings,SystemIntegration,Model,CopyWorkspace,CopyPage,CopyHistory,Query,Creation,History}.swift Tests/Preview.swift -o .build/Preview
folder=$(mktemp -d /private/tmp/DuoPreview.XXXXXXXX)
echo "$folder"
bundle="$folder/Preview.app/Contents"
mkdir -p "$bundle/MacOS" "$bundle/Resources"
cp .build/Preview "$bundle/MacOS/Preview"
cp -R Resources/*.lproj "$bundle/Resources/"
cp -X Artwork/DuoLinnk{.icns,-Mark.png,-Compact.png} "$bundle/Resources/"
cp Info.plist "$bundle/"
plutil -replace NSServices -json "[]" "$bundle/Info.plist"
plutil -replace CFBundleDocumentTypes -json "[]" "$bundle/Info.plist"
plutil -replace CFBundleExecutable -string Preview "$bundle/Info.plist"
plutil -replace CFBundleIdentifier -string com.7s8x.DuoLinnk.preview "$bundle/Info.plist"
"$bundle/MacOS/Preview" "$folder"
for n in {0..33}; do sips -Z 880 "$folder/$n.png" --out "$folder/p$n.png" >/dev/null; done
