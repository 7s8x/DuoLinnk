# DuoLinnk for Windows

Windows 版使用 **.NET 8 + WPF** 实现，界面沿用 macOS 版的结构与配色：左侧为工作区导航，右侧为四个工作区（硬链接、复制、查询、历史），设置窗口同样采用侧栏分类。

核心规则与 macOS 版保持一致：数据模型、冲突判定、核验与补链逻辑来自同一套设计。**复制写入由 Windows 自带的 `robocopy` 完成**。

## 环境要求

- Windows 10 / 11（x64）
- 运行：框架依赖版需要 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)；自包含单文件版无需安装
- 构建：.NET 8 SDK

## 构建与运行

在 `windows/` 目录执行（如 `dotnet` 不在 PATH 中，可用 `DOTNET=/path/to/dotnet` 指定）：

```sh
dotnet build DuoLinnk.Win/DuoLinnk.Win.csproj -c Release
dotnet run --project DuoLinnk.Win/DuoLinnk.Win.csproj -c Release
```

## 自检与界面探针

```sh
bash test.sh           # 只运行核心引擎自检（SelfTest）
bash test.sh --probe   # 追加界面探针（UiProbe），输出 38 张截图路径
```

- `DuoLinnk.SelfTest`：通过源码链接直接测试 `Core/`，覆盖硬链接计划/创建/核验/补链/恢复，以及 robocopy 参数生成、预检分类与替换备份等。
- `DuoLinnk.UiProbe`：在 STA 线程中启动真实 WPF 窗口与消息循环，按顺序触发预检、创建、查询、比对、核验、复制、替换、补链和各个对话框并逐张截图。探针会把夹具放在临时目录，并在开始前备份、结束后恢复 `%LOCALAPPDATA%\DuoLinnk\` 下的设置与历史记录。加 `--keep` 可保留夹具目录。

> 直接双击运行 `DuoLinnk.UiProbe.exe` 时，因输出目录同时存在 `DuoLinnk.exe` 与 `DuoLinnk.UiProbe.exe` 两个应用主机，会报程序集冲突；请使用 `bash test.sh --probe` 或 `dotnet run --project DuoLinnk.UiProbe`。

## 打包

```sh
bash pack.sh              # 框架依赖版 → windows/dist/DuoLinnk-win-x64
bash pack.sh standalone   # 自包含单文件 → windows/dist/DuoLinnk-win-x64-standalone/DuoLinnk.exe（约 66 MB）
```

打包前会先运行一遍核心自检。自包含单文件首次发布需要联网下载 win-x64 运行时包。产物不含 PDB。

## 功能对照

| 工作区 | Windows 实现 |
| --- | --- |
| 硬链接 | `CreateFileW` + `GetFileInformationByHandle` 读取文件身份，`CreateHardLinkW` 创建链接；同卷校验、跨卷拒绝；重名比对 SHA-256（一致时备份原件后转换）、`Repair` 补链、`ContinuePlan` 继续创建、`ConversionState`/`RestoreOriginal` 恢复原件 |
| 复制 | 预检分类（新增、内容相同、疑似相同、冲突、目录合并等）；写入全部交给 `robocopy`（`/E /COPY:DAT /DCOPY:DAT /R:n /W:n /MT:n /Z /XA:H /XC /XN /XO /XJ /NJH /NJS /NP /NDL /BYTES /UNILOG:<临时日志>`）；进度按目标大小轮询；暂停/继续用 `NtSuspendProcess`/`NtResumeProcess`；取消结束整棵进程树；替换项先 `MoveNoClobber` 成同目录 `DuoLinnk-<GUID>.backup`，再单文件 robocopy，失败自动回滚 |
| 查询 | 递归扫描、文件身份去重、链接数与已定位路径、未完全定位与警告、双文件比对、扫描报告、CSV 导出（UTF-8 带 BOM） |
| 历史 | 硬链接任务：筛选/搜索、核验、核验全部、补链预览与执行、继续创建、转换检查、忘记记录；复制记录：统计、备份与错误详情、复制历史、重新复制回填草稿 |
| 设置 | 通用（默认启动页）、硬链接（默认目标目录、冲突策略、跳过隐藏项）、查询（默认扫描目录、常用范围）、历史（记录开关与保留期限）、存储兼容性（只读检查与硬链接写入测试）、关于 |

## 与 macOS 版的差异

- 复制没有 APFS 克隆、rsync、分块传输与 SHA-256 校验流程；续传使用 robocopy `/Z`，重试使用 `/R` `/W`，多线程使用 `/MT`。复制历史的「重新复制」会把来源、目标与当时选项回填到新建复制页，由 robocopy 重新预检。
- 没有「服务」菜单（访达右键）与菜单栏快捷键；窗口为自绘标题栏，窗口按钮放在右上角（最小化、最大化/还原、关闭），双击标题栏最大化/还原，与 Windows 窗口逻辑一致；设置窗口右上角有关闭按钮，按 Esc 也可关闭。
- 硬链接只支持本地 NTFS / ReFS 卷；FAT32、exFAT 与网络位置不支持硬链接。
- 界面文字为简体中文。

## 数据位置

设置与历史保存在 `%LOCALAPPDATA%\DuoLinnk\`：

- `settings.json`：界面与默认行为设置
- `tasks.json`：硬链接任务历史
- `copies.json`：复制记录历史

## 目录结构

```
windows/
├─ DuoLinnk.Win/
│  ├─ Core/         # 与界面无关的引擎：LinkEngine、CopyEngine、Scanner、Store、Fs、Native、Models
│  ├─ Views/        # 四个工作区页面：LinkPage、CopyPage、QueryPage、HistoryPage
│  ├─ Dialogs/      # 提示、确认、高级选项、全部项目、冲突处理、补链预览、转换检查、扫描报告、额外范围
│  ├─ Controls/     # 分段控件、搜索框、速率曲线
│  ├─ Themes/Mac.xaml   # 调色板、字体与全部控件样式
│  ├─ MainWindow / SettingsWindow
│  └─ UiModels.cs
├─ DuoLinnk.SelfTest/   # 核心引擎自检控制台
├─ DuoLinnk.UiProbe/    # 界面自动化探针（截图 + 断言）
├─ test.sh
└─ pack.sh
```
