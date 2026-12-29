<img src="Artwork/DuoLinnk.png" width="96" alt="DuoLinnk">

# DuoLinnk for macOS

递归创建硬链接，查找同一文件的多个路径，核验并补建缺失的链接。

Native macOS hard link manager with recursive creation, path lookup and history verification. Available in English and Simplified Chinese.

**[v0.9.1 预发布版](https://github.com/7s8x/DuoLinnk/releases/tag/v0.9.1)** · macOS 13+ · Apple 芯片和 Intel · SwiftUI + AppKit · [MIT](LICENSE)

![查询文件的链接数和已定位路径](docs/images/query.png)

## 从下载目录整理媒体库

1. 在「查询」拖入下载目录，按链接数筛选。若显示「未完全定位」，把媒体库加入查询范围再刷新。也可以用「双文件比对」检查两个路径是否指向同一个文件。
2. 在「创建」添加来源并选择同卷目标目录。预览会列出待创建、已关联和冲突项。添加整个目录时保留顶层名称和子目录，普通文件通过硬链接关联。
3. 下载新文件后，在「历史」重新核验。进入「预览补链」，勾选需要新增或恢复的文件。目标多出的文件仅供查看。

**硬链接共享文件内容，无法替代备份。** 原地修改会影响所有关联路径。目标同名文件不会被覆盖，跨卷操作会被拒绝。取消或中断后保留已完成部分，请先重新核验。

| 创建预览 | 历史核验 |
| --- | --- |
| [![创建](docs/images/create.png)](docs/images/create.png) | [![历史](docs/images/history.png)](docs/images/history.png) |

## 安装与构建

DuoLink 自 v0.9.1 起更名为 DuoLinnk。升级前请退出旧版，两个版本共用设置和历史库，无需手动迁移。

候选包使用本机临时签名，尚未通过 Apple 公证。macOS 可能阻止打开下载的应用。建议使用带 Swift 5.9 或更高版本及 macOS SDK 的开发工具，在源码根目录构建。

```sh
zsh test.sh
zsh package.sh
```

首次构建生成 `dist/DuoLinnk.app`。以后请查看脚本输出的路径。需要双架构时执行 `zsh package.sh --universal`。无需第三方依赖。首次使用请选独立样本目录。

## 数据和兼容性

- 历史保存在本机 SQLite，可在设置中关闭新任务记录。CSV 和历史备份包含路径，分享前请检查。
- 访达右键「服务」支持查询、比对、添加来源和指定目标。创建前仍需手动确认。
- 外接盘、NAS 或同步盘建议先用「设置 → 存储兼容性」检查。写入测试会保留样本，可能同步至远端。本地关联不保证同步后仍有效。

[使用指南](docs/使用指南.md) · [测试结果与限制](docs/发布检查.md) · [更新记录](CHANGELOG.md)

Copyright © 2026 7s8x
