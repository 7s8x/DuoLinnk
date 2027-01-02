#!/usr/bin/env bash
# 打包 Windows 版本。用法：bash pack.sh [framework-dependent|standalone]
#   framework-dependent（默认）：需要目标机器安装 .NET 8 Desktop Runtime，产物在 dist/DuoLinnk-win-x64
#   standalone：自包含单文件（约 66 MB），首次发布需要联网获取运行时包，产物在 dist/DuoLinnk-win-x64-standalone
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-dotnet}"
command -v "$DOTNET" >/dev/null 2>&1 || { echo "未找到 dotnet，请安装 .NET 8 SDK 或设置 DOTNET 环境变量" >&2; exit 2; }

mode="${1:-framework-dependent}"
case "$mode" in
    framework-dependent) out="dist/DuoLinnk-win-x64" ;;
    standalone) out="dist/DuoLinnk-win-x64-standalone" ;;
    *) echo "用法：bash pack.sh [framework-dependent|standalone]" >&2; exit 2 ;;
esac

"$DOTNET" run --project DuoLinnk.SelfTest/DuoLinnk.SelfTest.csproj -c Release

if [[ "$mode" == "standalone" ]]; then
    "$DOTNET" publish DuoLinnk.Win/DuoLinnk.Win.csproj -c Release -r win-x64 --self-contained true \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
        -p:DebugType=none -o "$out"
else
    "$DOTNET" publish DuoLinnk.Win/DuoLinnk.Win.csproj -c Release -r win-x64 --self-contained false \
        -p:DebugType=none -o "$out"
fi

echo "$out"
