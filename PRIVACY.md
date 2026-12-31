# DuoLinnk for macOS 隐私说明

适用于 v1.1.0。DuoLinnk 无需账号。应用没有内置统计、广告或第三方崩溃上报 SDK。查询、复制、创建与核验在本机执行，使用本地磁盘时无需联网。

## 本机会保留什么

- **查询** 读取文件名、路径、文件大小、设备号、inode、链接数和卷属性等元数据。判断硬链接无需读取文件正文。查询结果留在当前会话。查询范围可以包括已配置的常用目录和历史关联路径，可在「设置 → 查询」调整。
- **复制** 按所选模式读取来源文件及属性，在目标目录创建临时文件，完成后以最终名称保存。复制队列和结果只在本次运行期间保留，不写入硬链接历史。异常退出可能留下隐藏的临时文件。网络共享或同步服务可能传输文件内容及属性。
- **历史** 默认永久保存硬链接创建任务。来源、目标、逐项文件身份、状态、时间和最近核验结果保存在 `~/Library/Application Support/DuoLink/tasks.sqlite`。为兼容旧版保留原目录名。数据库未提供应用层加密。
- **控制历史** 在「设置 → 历史」关闭记录后，新任务只在当前会话显示。既有历史不会自动清除，核验或补链仍可能更新原记录。到期记录需手动确认移除。忘记任务不删除硬链接，也不保证从系统备份或磁盘中安全擦除数据。
- **偏好设置** macOS 用户偏好保存语言、外观、默认目录、常用范围、更新仓库等选项。关闭历史不会清空这些偏好。

## 哪些操作可能使信息离开本机

1. 点击「检查更新」时，应用请求 GitHub API 的 `/repos/owner/repository/releases/latest`。GitHub 会收到仓库名、网络地址和请求头等连接信息。应用不附带文件路径、任务历史、文件内容或登录凭据。检查只读，不自动下载或安装。点击网页链接会交由浏览器访问 GitHub，适用其浏览器会话设置。
2. 访问 NAS、外接盘或同步目录时，系统和存储服务可能产生网络请求、下载或同步。手动确认「测试硬链接」后会新建独立样本目录并保留样本，可能被同步到远端。
3. CSV 报告和 JSON 历史备份没有加密，可能包含完整路径、用户名及任务明细。它们不包含原文件正文。只导入可信备份，导入后先核验。向 GitHub 提交问题前请隐藏截图和日志中的个人路径。
4. 复制路径会写入系统剪贴板，可能通过通用剪贴板同步。访达服务读取本次传入的文件选择。可选的后台通知显示任务结果或数量，不显示文件名和路径。

## English summary

DuoLinnk processes file metadata locally. Copies and temporary files are written to the selected destination, which may be a network share or a synced folder. Copy queues and results are session-only. Hard link history, including paths, is stored in a local SQLite database by default. Turn off recording in Settings → History to keep new tasks session-only. Existing records remain until removed. Preferences can retain folder paths independently.

Manual update checks send the selected repository name and ordinary connection metadata to GitHub. No file contents, local paths or task history are attached. No analytics or advertising SDK is included. CSV and JSON exports contain paths in plain text. Network shares, cloud storage and Universal Clipboard may transfer data through their respective services. Storage tests leave sample files in the selected directory.
