<img src="Artwork/DuoLinnk.png" width="128" alt="DuoLinnk">

# DuoLinnk

**两个名字，同一个文件。** · Two names, one file.

递归创建硬链接，智能复制文件和目录，查找同一文件的多个路径，核验历史任务并补建缺失链接。

DuoLinnk 提供 macOS 与 Windows 两个版本。两者使用同一套核心规则：数据模型、冲突判定、核验与补链逻辑一致，各自以所在平台的原生技术实现。

| | macOS | Windows |
| --- | --- | --- |
| 版本 | **v1.1.1（Build 21）** · [下载 Apple 芯片版](https://github.com/7s8x/DuoLinnk/releases/download/v1.1.1/DuoLinnk-1.1.1-macOS-arm64.zip) · [发布说明与校验文件](https://github.com/7s8x/DuoLinnk/releases/tag/v1.1.1) | 源码构建，详见 [`windows/README.md`](windows/README.md) |
| 运行环境 | macOS 13+，仅 Apple 芯片（arm64）；Intel Mac 请使用 [v1.0.1 通用版](https://github.com/7s8x/DuoLinnk/releases/tag/v1.0.1)，该版本不含智能复制 | Windows 10 / 11（x64） |
| 技术栈 | SwiftUI + AppKit | .NET 8 + WPF |
| 复制写入 | Smart Copy：APFS 克隆、分块读写、断点续传、重试、写后 SHA-256 校验，可选 rsync | Windows 自带的 `robocopy` |
| 界面语言 | 简体中文、英文 | 简体中文 |

**v1.1.1（Build 21）** 更新硬链接工作区。创建前可比对同名文件，转换时保留原件备份。任务支持排队、暂停和中断后继续创建。

[隐私说明](PRIVACY.md) · [MIT](LICENSE)

<!-- duolinnk-first-open:start -->
## 首次安装与打开

从 [DuoLinnk 发布页](https://github.com/7s8x/DuoLinnk/releases) 下载文件名以 `-macOS-arm64.zip` 结尾的应用压缩包和同版本的 `SHA256SUMS`。[核对压缩包的 SHA-256](#安装与升级) 后，解压并将 `DuoLinnk.app` 拖到「应用程序」，双击打开。

DuoLinnk 使用临时签名，尚未通过 Apple 公证。如果看到下图，先点左侧的 **「完成」**，保留应用。

![macOS 提示未打开 DuoLinnk，请点左侧的完成](docs/images/first-open.png)

仅在确认来源可信、校验值一致且看到上图提示时，按以下步骤操作。

1. 打开 ** → 系统设置 → 隐私与安全性**，向下滚动到 **「安全性」**。
2. 找到提到 **DuoLinnk** 的提示，点 **「仍要打开」**。按钮通常只保留约一小时。若已超时，再双击一次应用，点「完成」后返回这里。
3. 按系统提示验证身份并确认打开。以后通常可以直接双击启动。

如果系统提示应用已损坏或含有恶意软件，请停止安装。无需关闭 Mac 的安全保护。参考 [Apple 官方指南](https://support.apple.com/zh-cn/102445)。
<!-- duolinnk-first-open:end -->

> **硬链接共享文件内容，不能代替备份。** 从任一路径原地修改文件，其他关联路径也会看到变化。编辑器以新文件替换保存时可能解除关联。建议先在样本目录试用。

![查询文件的链接数和已定位路径](docs/images/query.png)

## 核心功能

两个版本都包含四个工作区，使用相同的判定规则：

| 工作区 | 能力 |
| --- | --- |
| 硬链接 | 按原目录结构批量创建硬链接；同卷校验，跨卷操作被拒绝；创建前预览待创建、已关联与冲突项；同名文件经 SHA-256 比对且明确确认后，备份原件并转换为硬链接；任务支持取消/中断后继续创建；历史中可重新核验、预览并补建缺失链接、检查转换与恢复原件 |
| 复制 | 预检新增、内容相同、疑似相同、冲突与目录合并；增量快筛依据大小、修改时间及可用历史，严格比对使用 SHA-256；逐项处理冲突，确认替换时保留同目录备份，失败自动回滚；支持队列与暂停/继续；复制历史可查看统计、备份与错误详情并重新复制 |
| 查询 | 递归扫描并按文件身份去重，列出链接数、已定位路径、未完全定位与警告；双文件比对；扫描报告；CSV 导出（含完整路径） |
| 历史 | 硬链接任务：筛选、搜索、核验（单个/全部）、补链预览与执行、继续创建、转换检查、忘记记录；复制记录：统计、备份与错误详情、重新复制回填草稿 |

## macOS 版

macOS 版使用 SwiftUI + AppKit 实现，提供简体中文与英文界面，并支持访达右键「服务」与菜单栏快捷键。下载与安装说明见上方「首次安装与打开」。

### 第一次使用

快捷键依次为硬链接（⌘1）、复制（⌘2）、查询（⌘3）和历史（⌘4）。

1. **硬链接**　添加文件或文件夹，选择同一个卷上的目标目录。预览会列出待创建、已关联和冲突项。添加整个文件夹时保留顶层目录和子目录。同名默认跳过，跨卷操作会被拒绝。仅对通过 SHA-256 比对且明确确认的项目，才会备份原件并转换。
2. **复制**　选择来源和目标，查看自动检查结果，点击「开始复制」。软件自动选择复制方式。「高级选项」仅影响本次任务。同名文件默认跳过。在「处理冲突」逐项选择后，确认替换会保留原件。增量快筛依据大小、修改时间及可用历史，严格比对使用 SHA-256。支持本地和已挂载共享目录，不自动连接远程服务。等待队列只在本次运行中保留。分块读写开启续传时，可在中断后从「历史 → 复制 → 预览补传」恢复。
3. **查询**　拖入下载目录。若出现「未完全定位」，把媒体库加入查询范围再刷新。用「双文件比对」检查两个路径是否指向同一个文件。
4. **历史**　在「复制」中按需核验内容、勾选缺失项补传，同名冲突不会被覆盖。「硬链接」中，来源新增文件或目标路径丢失后，点击「重新核验」。在「预览补链」中勾选需要补建的项目。目标额外文件仅供查看。取消或中断会保留已完成的部分，在「历史 → 硬链接」中选「继续创建」重新预检。若有未完成的转换，先选「检查转换」核对备份。

| 创建预览 | 历史核验 |
| --- | --- |
| [![创建](docs/images/create.png)](docs/images/create.png) | [![历史](docs/images/history.png)](docs/images/history.png) |

访达右键「服务」支持查询、比对、添加来源和指定目标。创建前仍需确认。外接盘、NAS 或同步盘建议先检查「设置 → 存储兼容性」。写入测试会保留样本，可能同步至远端。本机关联不保证同步后仍有效。

### 安装与升级

- 将应用压缩包和同版本的 `SHA256SUMS` 放在同一目录，在该目录执行下方命令（以 v1.1.1 为例，其他版本请替换版本号），确认应用压缩包显示 OK。校验用于检查文件是否完整。
- 升级前退出旧版，可先导出历史。DuoLink 自 v0.9.1 起更名为 DuoLinnk，沿用原设置和历史库，无需迁移。请勿同时运行两个版本。
- 在「设置 → 关于」手动检查正式版。不会自动安装。历史默认保留在本机，CSV 和 JSON 可能包含完整路径，分享前请检查。

```sh
grep '  DuoLinnk-1.1.1-macOS-arm64.zip$' SHA256SUMS | shasum -a 256 -c -
```

### 从源码构建

准备 Swift 5.9 或更新版本和 macOS SDK，无需第三方依赖。在含 Package.swift 的目录执行以下命令。测试会在本机临时目录保留样本。

```sh
zsh test.sh
zsh package.sh
```

首次构建生成 `dist/DuoLinnk.app`，再次构建请查看脚本输出路径。请在 Apple 芯片 Mac 上打包。

更多 macOS 文档：[使用指南](docs/使用指南.md) · [硬链接指南](docs/HardLinks.md) · [复制指南](docs/Copy.md) · [测试结果与限制](docs/发布检查.md)

## Windows 版

Windows 版源码位于 [`windows/`](windows/README.md)，使用 **.NET 8 + WPF** 实现，界面沿用 macOS 版的结构与配色：左侧工作区导航，右侧卡片式工作区与设置窗口。核心判定规则与 macOS 版一致，**复制写入由 Windows 自带的 `robocopy` 完成**。需要 Windows 10 / 11（x64）。

- **硬链接**　`CreateFileW` + `GetFileInformationByHandle` 读取文件身份，`CreateHardLinkW` 创建链接；同卷校验、跨卷拒绝；重名文件比对 SHA-256 后可确认备份原件并转换；支持核验、补链预览与执行、继续创建、转换检查与恢复原件。仅支持本地 NTFS / ReFS 卷。
- **复制**　预检分类、冲突处理、增量快筛与严格比对（预检时计算 SHA-256），替换项先备份为同目录 `DuoLinnk-<GUID>.backup`，失败自动回滚。写入全部交给 `robocopy`（`/E /COPY:DAT /DCOPY:DAT /R:n /W:n /MT:n /Z /XA:H /XC /XN /XO /XJ … /UNILOG`）；进度按目标大小轮询，暂停/继续使用进程挂起与恢复，取消结束整棵进程树。
- **查询 / 历史 / 设置**　与 macOS 版对应的扫描、比对、报告、CSV 导出、历史核验与补链、设置项（通用、硬链接、查询、历史、存储兼容性、关于）。设置与历史保存在 `%LOCALAPPDATA%\DuoLinnk\` 下的 `settings.json`、`tasks.json`、`copies.json`。
- **与 macOS 版的差异**　没有 APFS 克隆、rsync、分块传输与复制写后 SHA-256 校验，续传使用 robocopy `/Z`；没有访达「服务」与菜单栏快捷键；硬链接不支持 FAT32、exFAT 与网络位置；界面文字为简体中文；窗口按钮按 Windows 习惯位于右上角（最小化、最大化/还原、关闭），支持拖动标题栏与双击最大化。

```sh
cd windows
bash pack.sh              # 框架依赖版 → dist/DuoLinnk-win-x64，需要 .NET 8 Desktop Runtime
bash pack.sh standalone   # 自包含单文件 → dist/DuoLinnk-win-x64-standalone，无需安装运行时
bash test.sh --probe      # 核心自检 + 界面探针（38 张截图）
```

详细的构建方式、功能对照、目录结构与已知差异见 [windows/README.md](windows/README.md)。

## English

**[Download v1.1.1 (Build 21) for Apple silicon](https://github.com/7s8x/DuoLinnk/releases/download/v1.1.1/DuoLinnk-1.1.1-macOS-arm64.zip)** · [Release notes and checksums](https://github.com/7s8x/DuoLinnk/releases/tag/v1.1.1)

Review conflicts before creating links, queue jobs and resume interrupted work with a fresh preflight. Confirmed conversions keep a backup of the original. [Hard link guide](docs/HardLinks.md)

Smart Copy supports independent copies, APFS clones, resumable streams, retries, SHA-256 verification, selective recovery, incremental comparisons, replacements with backups and optional rsync. See the [Copy guide](docs/Copy.md) and [privacy notice](PRIVACY.md).

A Windows version lives in [`windows/`](windows/README.md). It uses .NET 8 + WPF with a Simplified Chinese interface and the same data model and decision rules as the macOS app; all copy writes are performed by the system `robocopy`. Build it with `bash pack.sh` (framework-dependent) or `bash pack.sh standalone` (self-contained single file) inside the `windows/` directory.

Version 1.1.1 requires Apple silicon and macOS 13 or later. Intel users can download [v1.0.1](https://github.com/7s8x/DuoLinnk/releases/tag/v1.0.1). Hard links share content and require the same volume. They do not protect against changes to the file.

The downloadable app is ad hoc signed and has not been notarized by Apple. If macOS cannot verify the app, click **Done**. Only if you trust the source and have verified the checksum, go to **System Settings → Privacy & Security → Open Anyway** and confirm. To build locally, run the commands above. [Privacy and data handling](PRIVACY.md#english-summary)

[使用指南](docs/使用指南.md) · [测试结果与限制](docs/发布检查.md) · [更新记录](CHANGELOG.md) · [反馈问题](https://github.com/7s8x/DuoLinnk/issues)

Copyright © 2026 7s8x
