#!/usr/bin/env bash
# 运行核心引擎自检与界面探针。可通过 DOTNET=/path/to/dotnet 指定 SDK。
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-dotnet}"
command -v "$DOTNET" >/dev/null 2>&1 || { echo "未找到 dotnet，请安装 .NET 8 SDK 或设置 DOTNET 环境变量" >&2; exit 2; }

"$DOTNET" run --project DuoLinnk.SelfTest/DuoLinnk.SelfTest.csproj -c Release

# 界面探针会启动真实 WPF 窗口、在临时目录创建夹具，并临时备份/恢复本机设置与历史记录。
# 加 --probe 才运行；不加只跑核心自检。
if [[ "${1:-}" == "--probe" ]]; then
    shots="$(mktemp -d)"
    "$DOTNET" run --project DuoLinnk.UiProbe/DuoLinnk.UiProbe.csproj -c Release -- "$shots"
    echo "界面截图：$shots"
fi
