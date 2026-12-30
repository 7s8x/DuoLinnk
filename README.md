<img src="Artwork/DuoLinnk.png" width="128" alt="DuoLinnk">

# DuoLinnk for macOS

**两个名字，同一个文件。** · Two names, one file.

递归创建硬链接，查找同一文件的多个路径，核验历史任务并补建缺失链接。

**[下载 v1.0.0 通用版](https://github.com/7s8x/DuoLinnk/releases/download/v1.0.0/DuoLinnk-1.0.0-macOS-Universal.zip)** · [发布说明与校验文件](https://github.com/7s8x/DuoLinnk/releases/tag/v1.0.0) · [隐私说明](PRIVACY.md) · [MIT](LICENSE)

macOS 13+ · Apple 芯片和 Intel 共用一个应用 · 简体中文和英文 · SwiftUI + AppKit

> **硬链接共享文件内容，不能代替备份。** 从任一路径原地修改文件，其他关联路径也会看到变化。编辑器以新文件替换保存时可能解除关联。建议先在样本目录试用。

![查询文件的链接数和已定位路径](docs/images/query.png)

## 第一次使用

1. **查询**　拖入下载目录。若出现「未完全定位」，把媒体库加入查询范围再刷新。用「双文件比对」检查两个路径是否指向同一个文件。
2. **创建**　添加文件或文件夹，选择同一个卷上的目标目录。预览会列出待创建、已关联和冲突项。添加整个文件夹时保留顶层目录和子目录。已有目标不会被覆盖，跨卷操作会被拒绝。
3. **历史**　来源新增文件或目标路径丢失后，点击「重新核验」。在「预览补链」中勾选需要补建的项目。目标额外文件仅供查看。取消或中断会保留已完成的部分，请先核验再继续。

| 创建预览 | 历史核验 |
| --- | --- |
| [![创建](docs/images/create.png)](docs/images/create.png) | [![历史](docs/images/history.png)](docs/images/history.png) |

访达右键「服务」支持查询、比对、添加来源和指定目标。创建前仍需确认。外接盘、NAS 或同步盘建议先检查「设置 → 存储兼容性」。写入测试会保留样本，可能同步至远端。本机关联不保证同步后仍有效。

## 安装与升级

- 下载 Universal ZIP，解压得到 `DuoLinnk.app`。发行包采用本机临时签名，未经 Developer ID 签名和 Apple 公证。macOS 可能阻止打开，遇到拦截时可从源码构建。
- 下载同一版本的 `SHA256SUMS` 后，在下载目录执行下方命令，确认应用压缩包显示 OK。校验用于检查文件是否完整。
- 升级前退出旧版，可先导出历史。DuoLink 自 v0.9.1 起更名为 DuoLinnk，沿用原设置和历史库，无需迁移。请勿同时运行两个版本。
- 在「设置 → 关于」手动检查正式版。不会自动安装。历史默认保留在本机，CSV 和 JSON 可能包含完整路径，分享前请检查。

```sh
grep '  DuoLinnk-1.0.0-macOS-Universal.zip$' SHA256SUMS | shasum -a 256 -c -
```

## 从源码构建

准备 Swift 5.9 或更新版本和 macOS SDK，无需第三方依赖。在含 Package.swift 的目录执行以下命令。测试会在本机临时目录保留样本。

```sh
zsh test.sh
zsh package.sh
```

首次构建生成 `dist/DuoLinnk.app`，再次构建请查看脚本输出路径。双架构打包使用 `zsh package.sh --universal`。

## English

DuoLinnk creates hard links recursively, locates linked paths and repairs missing links from task history. One Universal app supports Intel and Apple silicon on macOS 13 or later. Hard links share content and require the same volume. They do not protect against changes to the file.

The downloadable app is ad hoc signed and has not been notarized by Apple. macOS may block it. To build locally, run the commands above. [Privacy and data handling](PRIVACY.md#english-summary)

[使用指南](docs/使用指南.md) · [测试结果与限制](docs/发布检查.md) · [更新记录](CHANGELOG.md) · [反馈问题](https://github.com/7s8x/DuoLinnk/issues)

Copyright © 2026 7s8x
