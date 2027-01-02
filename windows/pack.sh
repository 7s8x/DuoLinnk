#!/usr/bin/env bash
# 打包 Windows 版本（自包含单文件，即开即用）。
# 用法：bash pack.sh [standalone]
# 产物：dist/DuoLinnk-win-x64-standalone/DuoLinnk.exe（约 66 MB，目标机器无需安装 .NET 运行时）。
# 本地开发调试请使用 dotnet run --project DuoLinnk.Win，或自行执行
# dotnet publish DuoLinnk.Win/DuoLinnk.Win.csproj -c Release -r win-x64 --self-contained false。
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-dotnet}"
command -v "$DOTNET" >/dev/null 2>&1 || { echo "未找到 dotnet，请安装 .NET 8 SDK 或设置 DOTNET 环境变量" >&2; exit 2; }

mode="${1:-standalone}"
if [[ "$mode" != "standalone" ]]; then
    echo "用法：bash pack.sh [standalone]" >&2
    exit 2
fi
out="dist/DuoLinnk-win-x64-standalone"

"$DOTNET" run --project DuoLinnk.SelfTest/DuoLinnk.SelfTest.csproj -c Release

"$DOTNET" publish DuoLinnk.Win/DuoLinnk.Win.csproj -c Release -r win-x64 --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none -o "$out"

echo "$out"
