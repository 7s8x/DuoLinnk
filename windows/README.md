# DuoLinnk for Windows

Windows 版使用 **.NET 8 + WPF** 实现，界面沿用 macOS 版的结构与配色：左侧为工作区导航，右侧为四个工作区（硬链接、复制、查询、历史），设置窗口同样采用侧栏分类。

核心规则与 macOS 版保持一致：数据模型、冲突判定、核验与补链逻辑来自同一套设计。**复制写入由 Windows 自带的 `robocopy` 完成**。

## 环境要求

- Windows 10 / 11（x64）
- 运行：打包产物为自包含单文件，无需安装 .NET 运行时
- 构建：.NET 8 SDK（本地如需框架依赖版运行，另装 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)）

## 构建与运行

在 `windows/` 目录执行（如 `dotnet` 不在 PATH 中，可用 `DOTNET=/path/to/dotnet` 指定）：

```sh
dotnet build DuoLinnk.Win/DuoLinnk.Win.csproj -c Release
dotnet run --project DuoLinnk.Win/DuoLinnk.Win.csproj -c Release
```

## 自检与界面探针

```sh
bash test.sh           # 只运行核心引擎自检（SelfTest）
bash test.sh --probe   # 追加界面探针（UiProbe），输出 41 张截图路径
```

- `DuoLinnk.SelfTest`：通过源码链接直接测试 `Core/`，覆盖硬链接计划/创建/核验/补链/恢复，复制预检分类、按清单执行、替换安全边界（目标被删除、等长修改、暂存期间目标被改、批量替换无暂存残留、robocopy 失败状态判定、提交失败后恢复记录保留、目标目录被替换与预检后新出现目录）、历史损坏保护、取消进度持久化等。
- `DuoLinnk.UiProbe`：在 STA 线程中启动真实 WPF 窗口与消息循环，按顺序触发预检、创建、查询、比对、核验、复制、替换、补链和各个对话框并逐张截图。自检与探针通过环境变量 `DUOLINNK_DATA_DIR` 使用独立数据目录，不会读写真实的用户设置与历史记录。夹具放在临时目录，加 `--keep` 可保留夹具目录。

> 直接双击运行 `DuoLinnk.UiProbe.exe` 时，因输出目录同时存在 `DuoLinnk.exe` 与 `DuoLinnk.UiProbe.exe` 两个应用主机，会报程序集冲突；请使用 `bash test.sh --probe` 或 `dotnet run --project DuoLinnk.UiProbe`。

## 打包

```sh
bash pack.sh   # 自包含单文件 → dist/DuoLinnk-win-x64-standalone/DuoLinnk.exe（约 66 MB）
```

打包前会先运行一遍核心自检。产物为自包含单文件：目标机器无需安装 .NET 运行时，即开即用；首次启动会把内置原生库解压到临时目录，之后复用。产物不含 PDB。本地开发调试使用 `dotnet run --project DuoLinnk.Win`；如需框架依赖版（约 546 KB，需安装 .NET 8 Desktop Runtime），可自行执行 `dotnet publish DuoLinnk.Win/DuoLinnk.Win.csproj -c Release -r win-x64 --self-contained false -o dist/DuoLinnk-win-x64`。

## 功能对照

| 工作区 | Windows 实现 |
| --- | --- |
| 硬链接 | `CreateFileW` + `GetFileInformationByHandle` 读取文件身份，`CreateHardLinkW` 创建链接；同卷校验、跨卷拒绝；重名比对 SHA-256（一致时备份原件后转换）、`Repair` 补链、`ContinuePlan` 继续创建、`ConversionState`/`RestoreOriginal` 恢复原件 |
| 复制 | 预检分类（新增、内容相同、疑似相同、冲突、目录合并等）；目录用系统目录 API 按预检顺序创建（创建前复核目标父目录身份），文件内容全部交给 `robocopy`，并严格按预检清单执行（按来源目录分组、显式列出文件名，`/COPY:DAT /DCOPY:DAT /R:n /W:n /MT:n /Z /XC /XN /XO /XJ /NJH /NJS /NP /NDL /BYTES /UNILOG:<临时日志>`），执行前复核来源身份与大小及目标目录身份（存在目录、不是重解析点、仍在目标卷、预检已存在的目录身份一致、预检后新出现且非任务创建的目录不使用；创建目录、普通复制、安全替换三个阶段共用同一检查），预检之后新增的内容不会被带出；进度按 robocopy 日志增量累计解析（无法解析时低频抽样兜底，二者取较大值）；暂停/继续用 `NtSuspendProcess`/`NtResumeProcess`；取消结束整棵进程树；确认替换的项不进入普通复制阶段，单独走安全替换：先把恢复信息写入复制记录并落盘，再把新文件写入独立暂存目录，校验通过后对目标做最后一次完整复核（身份、大小、修改时间精确一致与严格模式摘要）才备份原件并原子提交，原件备份一落地即持久化恢复信息，提交失败自动还原；暂存目录在成功、取消或失败后都会清理（内容均为来源副本，删除失败时保留并提示）；结果以逐项核验（大小、修改时间、严格模式含 SHA-256、替换后与暂存副本文件身份比对）为准，robocopy 退出码 ≥ 8 也参与最终状态判定（复制完成 / 复制有错误 / 待核验 / 需要恢复 / 已取消） |
| 查询 | 递归扫描、文件身份去重、链接数与已定位路径、未完全定位与警告、双文件比对、扫描报告、CSV 导出（UTF-8 带 BOM） |
| 历史 | 硬链接任务：筛选/搜索、核验、核验全部、补链预览与执行、继续创建、转换检查、忘记记录；复制记录：统计、备份与错误详情、复制历史、重新复制回填草稿 |
| 设置 | 通用（默认启动页）、硬链接（默认目标目录、冲突策略、跳过隐藏项）、查询（默认扫描目录、常用范围）、历史（记录开关与保留期限）、存储兼容性（只读检查与硬链接写入测试）、关于 |

## 与 macOS 版的差异

- 复制没有 APFS 克隆、rsync、分块传输与 SHA-256 校验流程；续传使用 robocopy `/Z`，重试使用 `/R` `/W`，多线程使用 `/MT`。复制历史的「重新复制」会把来源、目标与当时选项回填到新建复制页，由 robocopy 重新预检。
- 没有「服务」菜单（访达右键）与菜单栏快捷键；窗口为自绘标题栏，窗口按钮放在右上角（最小化、最大化/还原、关闭），双击标题栏最大化/还原，与 Windows 窗口逻辑一致；设置窗口右上角有关闭按钮，按 Esc 也可关闭。有任务进行中（含暂停的复制）时退出会先确认；确认后清空等待队列、取消当前任务并结束 robocopy 子进程树，等任务收尾完成后再关闭窗口。
- 硬链接只支持本地 NTFS / ReFS 卷；FAT32、exFAT 与网络位置不支持硬链接。
- 界面文字为简体中文。

## 数据位置

设置与历史保存在 `%LOCALAPPDATA%\DuoLinnk\`（设置环境变量 `DUOLINNK_DATA_DIR` 可指向其他目录）：

- `settings.json`：界面与默认行为设置
- `tasks.json`：硬链接任务历史
- `copies.json`：复制记录历史

历史文件每次保存采用「临时文件 + 原子替换」，并保留上一份有效内容为 `*.json.bak`；读取或写入前发现文件损坏时，会把损坏文件改名为 `*.json.corrupt-<时间戳>` 保留，不用空数据覆盖。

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
