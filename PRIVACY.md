# DuoLinnk for macOS 隐私说明

适用于含智能复制的 macOS 版本。DuoLinnk 无需账号。应用没有内置统计、广告或第三方崩溃上报 SDK。查询、复制、创建与核验在本机执行，使用本地磁盘时无需联网。

## Windows 版

Windows 版同样无需账号，不检查更新，没有统计、广告或崩溃上报。仅在点击「GitHub ↗」或「隐私说明 ↗」时交由默认浏览器打开网页。

设置与历史以未加密的 JSON 保存在 `%LOCALAPPDATA%\DuoLinnk\`：`settings.json`（偏好设置）、`tasks.json`（硬链接历史与转换恢复记录）、`copies.json`（复制历史），可能包含完整路径、备份路径与文件身份，不保存文件正文。关闭记录后新任务仅在当前会话有效；忘记记录不会删除硬链接、目标文件或备份。为防止历史文件损坏丢失，每次写入会保留上一份备份 `tasks.json.bak`、`copies.json.bak`；读取失败时，损坏文件会改名为 `tasks.json.corrupt-<时间戳>`、`copies.json.corrupt-<时间戳>` 保留在同目录等待人工处理。这些备份与损坏文件同样是明文 JSON，可能包含完整路径、文件身份及旧任务数据；「忘记记录」只删除主文件，备份与损坏文件中仍可能残留旧记录，不再需要时请手动删除。复制写入由系统自带的 `robocopy.exe` 完成，替换前会把原件改名为同目录下的 `DuoLinnk-<GUID>.backup`，这类文件可能被同步。查询、复制、CSV 导出与存储测试的说明同样适用：导出文件为明文，测试会在所选目录留下样本。

## 本机会保留什么

- **查询** 读取文件名、路径、文件大小、设备号、inode、链接数和卷属性等元数据。判断硬链接无需读取文件正文。查询结果留在当前会话。查询范围可以包括已配置的常用目录和历史关联路径，可在「设置 → 查询」调整。
- **复制** 按所选模式读取来源文件及属性，在目标目录创建临时文件。网络共享缺少排他重命名能力时，会以最终名称排他新建，再写入和校验；完成前其他设备可能读到部分内容，异常中断时可能留下未完成文件。等待队列仅本次有效。历史记录默认开启，已启动的复制任务会在本机 `~/Library/Application Support/DuoLink/copies.sqlite` 保存来源和目标路径、文件与卷标识、复制方式、状态、错误、重试次数以及启用续传或校验时的检查点、临时文件名和 SHA-256 摘要。数据库没有应用层加密，不保存文件正文。取消或退出可在目标保留隐藏的 .partial 文件，其中可能包含部分或全部文件内容。忘记记录后不能再通过该记录恢复，已有文件不会删除。复制历史独立于硬链接保留期限和 JSON 备份，默认保留至手动忘记。关闭记录时，等待中的新任务也会停止记录和持久化续传，重新开启不会追溯记录。运行中的任务沿用启动时的设置，已保存的任务仍能按用户要求继续更新。网络共享或同步服务可能传输文件内容及属性。
- **增量与替换** 严格比对会读取同名文件的内容。启用记录时，复制历史还会保存比较结果、来源和目标的大小与时间、可用的摘要、所选引擎路径与版本、原件备份路径。移动原件前先记录拟用路径，失败时可能保留待核对的记录。关闭记录时，请在退出前自行保存结果中的原件与备份对应关系。替换将原件留在目标目录，备份和临时文件也可能被同步。忘记任务不会移除这些文件。
- **可选 rsync** 选择后在预检时运行版本查询，复制时将来源和临时目标路径传给该本地程序。只选择可信程序，它以当前用户权限运行。暂存目录 `.duolinnk-rsync-…` 可含完整明文副本。正常取消时尝试清理已确认的副本，遇到异常退出、断连或无法确认归属时可能留下文件。请按提示检查目录，确认内容后再处理。DuoLinnk 不配置 SSH、远程 rsync 服务或保存其凭据。
- **硬链接转换** 选择同名冲突后可能读取两端内容用于 SHA-256 比对。确认转换会在目标目录生成临时链接并保留原件备份，备份可能被同步。开启记录时，任务历史和 JSON 导出可含备份路径。未完成转换的本机恢复信息还可包含原件身份、时间、大小、SHA-256、父目录身份和临时链接名，这些恢复信息不随 JSON 导出。恢复和核对旧任务时会读取备份内容。本机恢复记录可含恢复时间。临时链接仅在用户确认后移到废纸篓，仍可能计入链接数。忘记记录不会删除备份。等待队列仅本次会话有效，关闭记录同时影响尚未启动的任务。
- **历史** 默认永久保存硬链接创建任务。来源、目标、逐项文件身份、状态、时间和最近核验结果保存在 `~/Library/Application Support/DuoLink/tasks.sqlite`。为兼容旧版保留原目录名。数据库未提供应用层加密。
- **控制历史** 在「设置 → 历史」关闭记录后，新任务只在当前会话显示。既有历史不会自动清除，核验或补链仍可能更新原记录。到期记录需手动确认移除。忘记任务不删除硬链接，也不保证从系统备份或磁盘中安全擦除数据。
- **偏好设置** macOS 用户偏好保存语言、外观、默认目录、常用范围、更新仓库等选项。关闭历史不会清空这些偏好。

## 哪些操作可能使信息离开本机

1. 点击「检查更新」时，应用请求 GitHub API 的 `/repos/owner/repository/releases/latest`。GitHub 会收到仓库名、网络地址和请求头等连接信息。应用不附带文件路径、任务历史、文件内容或登录凭据。检查只读，不自动下载或安装。点击网页链接会交由浏览器访问 GitHub，适用其浏览器会话设置。
2. 访问 NAS、外接盘或同步目录时，系统和存储服务可能产生网络请求、下载或同步。手动确认「测试硬链接」后会新建独立样本目录并保留样本，可能被同步到远端。
3. CSV 报告和 JSON 历史备份没有加密，可能包含完整路径、用户名及任务明细。它们不包含原文件正文。只导入可信备份，导入后先核验。向 GitHub 提交问题前请隐藏截图和日志中的个人路径。
4. 复制路径会写入系统剪贴板，可能通过通用剪贴板同步。访达服务读取本次传入的文件选择。可选的后台通知显示任务结果或数量，不显示文件名和路径。

## English summary

Reviewing a hard link conflict can read both files for SHA-256 comparison. Conversion creates a temporary link and keeps a sibling backup. History and JSON exports may include backup paths. Local recovery journals can also contain original file identity, time, size, SHA-256, parent identity and temporary link names. These journal details are excluded from JSON exports. Restoration and reconciliation read the backup. Local journals may include the restoration time. Moving a temporary link to Trash requires confirmation and may leave its link count unchanged. Synced folders may upload backups. Forgetting a job does not remove them.

On Windows, to guard against corrupted history files every write keeps one previous plain-text backup (`tasks.json.bak`, `copies.json.bak`), and unreadable files are renamed to `*.json.corrupt-<timestamp>` for manual review. Forgetting a record removes only the main file; these backups and quarantined files may still contain old paths, identities and task data. Delete them manually when no longer needed.

DuoLinnk processes file metadata locally. Copies and temporary files are written to the selected destination, which may be a network share or a synced folder. Queued jobs are session-only. By default, started copies keep local SQLite records of paths, identities, errors and progress. Verification or resuming may store SHA-256 digests. Partial files may remain at the destination. On shares without exclusive rename, a newly created file may be visible under its final name before verification finishes. Forgetting a record removes recovery information without removing files. Copy history is excluded from hard link retention and JSON exports. Hard link history, including paths, is stored in a local SQLite database by default. Turn off recording in Settings → History to keep new tasks session-only. Existing records remain until removed. Preferences can retain folder paths independently.

Turning recording off also disables persistent resume for queued new jobs. Turning it back on does not opt those jobs back in. Running jobs keep their original settings. Explicit recovery may update an existing record. Local databases have no app-level encryption. Both partial files and hidden rsync staging folders may contain complete plaintext copies, even with history off. Cancellation attempts to remove identified staging files. Check the indicated folder if cleanup fails, the share disconnects or the app exits unexpectedly.

When recording is on, a proposed backup path is saved before moving an original. An interruption can leave an unconfirmed entry. With recording off, save the mapping shown in the session before quitting. Strict comparison reads matching files. History may store comparison metadata, engine paths and versions, digests and backup paths. Replacements keep the original next to the new file. The optional rsync executable receives paths and runs with your privileges. Only choose trusted executables.

Manual update checks send the selected repository name and ordinary connection metadata to GitHub. No file contents, local paths or task history are attached. No analytics or advertising SDK is included. CSV and JSON exports contain paths in plain text. Network shares, cloud storage and Universal Clipboard may transfer data through their respective services. Storage tests leave sample files in the selected directory.
