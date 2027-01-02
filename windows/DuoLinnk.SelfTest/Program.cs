using System.Text;
using DuoLinnk.Core;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name);
    if (!ok) failures++;
}
void Section(string name) => Console.WriteLine("\n== " + name);

var root = Path.Combine(Path.GetTempPath(), "duolinnk-selftest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);
Console.WriteLine("workspace: " + root);
// 数据隔离：自检全程使用独立数据目录，不读写真实用户设置与历史。
Environment.SetEnvironmentVariable("DUOLINNK_DATA_DIR", Path.Combine(root, "data"));

string Write(string rel, int bytes)
{
    var path = Path.Combine(root, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var data = new byte[bytes];
    new Random(rel.GetHashCode()).NextBytes(data);
    File.WriteAllBytes(path, data);
    return path;
}

try
{
    var src = Path.Combine(root, "src", "纪录片");
    var a = Write(@"src\纪录片\海边.txt", 120);
    var b = Write(@"src\纪录片\sub\第1集.bin", 300_000);
    var c = Write(@"src\纪录片\sub\第2集.bin", 50_000);
    var empty = Path.Combine(src, "空目录");
    Directory.CreateDirectory(empty);
    var dest = Path.Combine(root, "dest", "媒体库");
    Directory.CreateDirectory(dest);

    // ── 硬链接：预检 + 创建 ──
    Section("硬链接 预检与创建");
    var engine = new LinkEngine();
    var sources = new List<SourceRef> { new() { Url = src } };
    var plan = engine.Plan(sources, dest, false, false);
    Check(plan.Entries.Count(e => e.Result == "待创建") == 3, "预检：3 个待创建文件");
    Check(plan.Entries.Any(e => e.Dir && e.Result == "目录" && e.Dst.EndsWith("空目录")), "预检：保留空目录");
    var gate = new Gate();
    var job = engine.Execute(plan, gate, null, null, null);
    Check(job.Status == "成功", "创建：状态成功 -> " + job.Status);
    Check(job.Entries.Count(e => e.Result == "已创建") == 3, "创建：3 个硬链接已创建");
    var dstB = Path.Combine(dest, "纪录片", "sub", "第1集.bin");
    var fb = Fs.FactOf(b)!;
    var db = Fs.FactOf(dstB)!;
    Check(fb.ConfirmedLink(db) && db.Count == 2, "身份：目标与来源同一文件，链接数 2");
    Check(Directory.Exists(Path.Combine(dest, "纪录片", "空目录")), "目录：空目录已创建");

    // ── 再次预检：已关联 ──
    var plan2 = engine.Plan(sources, dest, false, false);
    Check(plan2.Entries.Where(e => !e.Dir).All(e => e.Result == "已关联"), "重复预检：全部已关联");
    Check(!plan2.Files.Any(e => e.Result == "待创建"), "重复预检：没有待创建项");

    // ── 核验 ──
    Section("硬链接 核验");
    var verified = engine.Verify(job);
    Check(verified.Summary == "关联正常", "核验：关联正常 -> " + verified.Summary);
    Check(verified.Entries.Where(e => !e.Dir).All(e => e.Check == "仍关联"), "核验：全部仍关联");

    // ── 目标缺失 → 补链 ──
    File.Delete(dstB);
    var broken = engine.Verify(job);
    Check(broken.Summary == "1 项待处理", "缺文件后核验：1 项待处理 -> " + broken.Summary);
    Check(broken.Candidates.Count == 1 && broken.Candidates[0].Check == "目标缺失", "候选：目标缺失 1 项");
    var repair = engine.Repair(job, broken.Candidates, new Gate());
    Check(repair.Count == 1 && repair.Failed.Count == 0, "补链：补建 1 项");
    Check(engine.Verify(repair.Job).Summary == "关联正常", "补链后核验：关联正常");
    // 来源新增文件 → 核验发现新增 → 补链记录为增量补建
    var added = Write(@"src\纪录片\新增.txt", 999);
    var withNew = engine.Verify(repair.Job);
    Check(withNew.Candidates.Count == 1 && withNew.Candidates[0].Check == "新增文件", "核验：发现新增文件 1 项");
    var repair2 = engine.Repair(withNew, withNew.Candidates, new Gate());
    Check(repair2.Count == 1 && repair2.Job.Entries.Any(e => e.Result == "增量补建" && e.Dst.EndsWith("新增.txt")), "补链：新增文件记为增量补建");
    Check(engine.Verify(repair2.Job).Summary == "关联正常", "补链后核验：含新增文件仍关联正常");

    // ── 同名冲突 → 比对 → 备份后转换 ──
    Section("硬链接 冲突与转换");
    var dest2 = Path.Combine(root, "dest2");
    Directory.CreateDirectory(Path.Combine(dest2, "纪录片", "sub"));
    File.Copy(a, Path.Combine(dest2, "纪录片", "海边.txt"));   // 同名同内容
    File.WriteAllText(Path.Combine(dest2, "纪录片", "sub", "第1集.bin"), "different content");
    var plan3 = engine.Plan(sources, dest2, false, false);
    var clashSame = plan3.Entries.First(e => e.Dst.EndsWith("海边.txt"));
    var clashDiff = plan3.Entries.First(e => e.Dst.EndsWith("第1集.bin"));
    Check(clashSame.Result == "同名冲突" && clashDiff.Result == "同名冲突", "预检：2 个同名冲突");
    var cmpSame = engine.CompareLink(clashSame, plan3.DestKey);
    var cmpDiff = engine.CompareLink(clashDiff, plan3.DestKey);
    Check(cmpSame.Equal && cmpSame.SourceSize == cmpSame.TargetSize, "比对：同内容可转换");
    Check(!cmpDiff.Equal, "比对：不同内容不可转换");

    var approved = new Dictionary<string, LinkComparison> { [clashSame.Dst] = cmpSame };
    var convJob = engine.Execute(plan3, new Gate(), approved, null, null);
    Check(convJob.Status == "部分完成", "转换：未授权冲突计入未处理 -> " + convJob.Status);
    var convEntry = convJob.Entries.First(e => e.Dst == clashSame.Dst);
    Check(convEntry.Result == "已创建" && convEntry.LinkBackup != null && File.Exists(convEntry.LinkBackup), "转换：已创建并保留备份");
    var srcA = Fs.FactOf(a)!; var dstA = Fs.FactOf(clashSame.Dst)!;
    Check(srcA.ConfirmedLink(dstA), "转换：目标与来源共享数据");
    Check(convEntry.Conversion != null && engine.ConversionState(convEntry, convJob) == "转换完成，备份已保留", "转换：状态=转换完成，备份已保留");
    var diffEntry = convJob.Entries.First(e => e.Dst == clashDiff.Dst);
    Check(diffEntry.Result == "同名冲突" || diffEntry.Result.Contains("已存在"), "未授权项保持不动 -> " + diffEntry.Result);
    Check(File.ReadAllText(clashDiff.Dst) == "different content", "未授权项目标文件未被修改");

    // ── 查询扫描 ──
    Section("查询：硬链接定位");
    var scanner = new Scanner();
    var report = scanner.Report(new List<string> { src }, true, new List<string> { dest }, null, null);
    var hitB = report.Hits.FirstOrDefault(h => h.Id == b);
    Check(hitB != null && hitB.Count == 2 && hitB.Paths.Count == 2, $"查询：第1集.bin 链接数 2，已定位 {hitB?.Paths.Count}");
    Check(hitB != null && hitB.Paths.Contains(dstB), "查询：找到 dest 中的关联路径");
    Check(hitB?.State == "已定位", "查询：状态已定位 -> " + hitB?.State);
    Check(report.Stats.Multi >= 1 && report.Stats.Warnings == 0, $"统计：多链接 {report.Stats.Multi}，警告 {report.Stats.Warnings}");
    var csv = Scanner.Csv(report.Hits, src, DateTime.Now);
    Check(csv.Contains("组号,文件名") && csv.Contains(dstB), "CSV：包含表头与关联路径");

    // ── robocopy 复制 ──
    Section("复制：robocopy 预检与执行");
    var copySrc = Path.Combine(root, "copysrc", "资料");
    Write(@"copysrc\资料\文档.txt", 4000);
    Write(@"copysrc\资料\视频\片段.bin", 1_500_000);
    var copyDest = Path.Combine(root, "copydest");
    Directory.CreateDirectory(copyDest);
    var copy = new CopyEngine();
    var options = new CopyOptions { Threads = 4 };
    var copyPlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, options);
    Check(copyPlan.Count == 2 && copyPlan.Folders == 2, $"复制预检：待复制 {copyPlan.Count}，目录 {copyPlan.Folders}");
    Check(copyPlan.Ready, "复制预检：可执行");
    var record = new CopyRecord { Title = copyPlan.Title, Dest = copyDest, Total = copyPlan.Count, Writes = copyPlan.Size };
    var result = copy.Copy(copyPlan, new Gate(), record, _ => { }, CancellationToken.None);
    Check(result.Status == "复制完成" && result.Progress.Failed == 0, $"复制：完成，失败 {result.Progress.Failed}");
    Check(File.Exists(Path.Combine(copyDest, "资料", "视频", "片段.bin")), "复制：子目录文件已写入");
    Check(new FileInfo(Path.Combine(copyDest, "资料", "视频", "片段.bin")).Length == 1_500_000, "复制：文件大小一致");
    var s1 = Fs.Sha256(Path.Combine(copySrc, "视频", "片段.bin")); var d1 = Fs.Sha256(Path.Combine(copyDest, "资料", "视频", "片段.bin"));
    Check(s1 == d1, "复制：SHA-256 一致");

    // 增量：再次预检应为跳过
    var again = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, options);
    Check(again.Count == 0 && again.Skipped == 2 && !again.Ready, $"重复预检：跳过 {again.Skipped}，无需复制");

    // 修改目标 → 分类为 大小不同 且可替换
    var dstFile = Path.Combine(copyDest, "资料", "文档.txt");
    File.WriteAllText(dstFile, "changed");
    var conflictPlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, options);
    var conflictItem = conflictPlan.Items.First(i => i.Dst == dstFile);
    Check(conflictItem.Classification == "大小不同" && conflictItem.Replaceable, "复制预检：大小不同，可替换 -> " + conflictItem.Classification);
    conflictPlan.SelectReplacements(new HashSet<string> { dstFile });
    Check(conflictPlan.Count == 1 && conflictPlan.Replacements.Count == 1, "选择替换：待复制 1 项");
    var record2 = new CopyRecord { Title = conflictPlan.Title, Dest = copyDest, Total = conflictPlan.Count, Writes = conflictPlan.Size };
    var result2 = copy.Copy(conflictPlan, new Gate(), record2, _ => { }, CancellationToken.None);
    Check(result2.Status == "复制完成" && result2.Progress.Backups.Count == 1, $"替换：完成，备份 {result2.Progress.Backups.Count}");
    Check(File.Exists(result2.Progress.Backups[0]) && new FileInfo(result2.Progress.Backups[0]).Name.StartsWith("DuoLinnk-"), "替换：保留 .backup 原件");
    Check(File.ReadAllText(dstFile) == File.ReadAllText(Path.Combine(copySrc, "文档.txt")), "替换：目标内容已更新");

    // 全部文件模式：同名即冲突
    var allPlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, new CopyOptions { Incremental = false });
    Check(allPlan.Count == 0 && allPlan.Items.Count(i => i.Classification == "同名冲突") == 2, "全部文件：2 项同名冲突，默认跳过");

    // 严格比对
    var strictPlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, new CopyOptions { Strict = true });
    Check(strictPlan.Items.Any(i => i.Classification == "内容相同"), "增量+严格比对：内容相同");

    // 命令行参数检查（按预检清单逐文件复制，不再整目录 /E）
    var cmdArgs = CopyEngine.BuildArgs(new CopyOptions(), copySrc, Path.Combine(copyDest, "资料"),
        new[] { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt" }, @"C:\temp\log.log");
    Check(cmdArgs.Contains("/XC /XN /XO") && !cmdArgs.Contains("/E") && cmdArgs.Contains("/UNILOG:") && cmdArgs.Contains("/MT:8"),
        "参数：逐文件 /XC /XN /XO /MT /UNILOG，无 /E");

    // ── 复制范围与执行隔离 ──
    Section("复制 范围一致与失败判定");
    var resumed = Path.Combine(copyDest, "资料", "视频", "片段.bin");
    File.Delete(resumed);
    var dotDir = Path.Combine(copySrc, ".git");
    Directory.CreateDirectory(dotDir);
    File.WriteAllText(Path.Combine(dotDir, "config"), "[core]");
    var hiddenPath = Path.Combine(copySrc, "hidden.bin");
    File.WriteAllBytes(hiddenPath, new byte[100]);
    File.SetAttributes(hiddenPath, FileAttributes.Hidden);
    var foreignDst = Path.Combine(copyDest, "资料", "外来文件.txt");
    File.WriteAllText(foreignDst, "foreign");
    var scopeOptions = new CopyOptions { Threads = 4, SkipHidden = true };
    var scopePlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, scopeOptions);
    Check(scopePlan.Count == 1 && scopePlan.Items.First(i => i.Pending).Dst.EndsWith("片段.bin"),
        $"范围：预检仅 1 项（不含 .git 与隐藏文件）-> {scopePlan.Count}");
    // 预检之后来源再新增文件：执行不得带出清单之外的内容。
    File.WriteAllText(Path.Combine(copySrc, "预检后新增.txt"), "late");
    var scopeRecord = new CopyRecord { Title = scopePlan.Title, Dest = copyDest, Total = scopePlan.Count, Writes = scopePlan.Size };
    var scopeResult = copy.Copy(scopePlan, new Gate(), scopeRecord, _ => { }, CancellationToken.None);
    Check(scopeResult.Status == "复制完成" && scopeResult.Progress.Failed == 0, $"范围：执行完成，失败 {scopeResult.Progress.Failed}");
    Check(File.Exists(resumed), "范围：清单内文件已复制");
    Check(!Directory.Exists(Path.Combine(copyDest, "资料", ".git")) && !File.Exists(Path.Combine(copyDest, "资料", "hidden.bin")),
        "范围：.git 与隐藏文件未进入目标");
    Check(File.ReadAllText(foreignDst) == "foreign", "范围：预检之外的目标文件未被触碰");
    Check(!File.Exists(Path.Combine(copyDest, "资料", "预检后新增.txt")), "范围：预检后新增的来源文件未复制");

    // 来源消失：robocopy 无可写项也不误报成功
    var vanishPlan = copy.Plan(new List<SourceRef> { new() { Url = copySrc } }, copyDest, scopeOptions);
    Check(vanishPlan.Count == 1, $"失败判定：来源待复制 1 项 -> {vanishPlan.Count}");
    File.Delete(Path.Combine(copySrc, "预检后新增.txt"));
    var vanishRecord = new CopyRecord { Title = vanishPlan.Title, Dest = copyDest, Total = vanishPlan.Count, Writes = vanishPlan.Size };
    var vanishResult = copy.Copy(vanishPlan, new Gate(), vanishRecord, _ => { }, CancellationToken.None);
    Check(vanishResult.Status == "复制有错误" && vanishResult.Progress.Failed == 1,
        $"失败判定：来源消失计为失败 -> {vanishResult.Status} / {vanishResult.Progress.Failed}");
    Check(vanishRecord.Notes.Any(n => n.Contains("待核验") || n.Contains("来源已变化")), "失败判定：备注说明待核验原因");

    // ── 替换安全边界 ──
    Section("复制 替换安全与失败状态");

    // 目标在预检后、执行前被删除：普通复制阶段不得绕过安全替换流程写入。
    var delSrcDir = Path.Combine(root, "repl-del-src");
    var delDstDir = Path.Combine(root, "repl-del-dst");
    var delSrcFile = Path.Combine(delSrcDir, "doc.txt");
    var delDstFile = Path.Combine(delDstDir, "repl-del-src", "doc.txt");
    Directory.CreateDirectory(delSrcDir);
    Directory.CreateDirectory(Path.GetDirectoryName(delDstFile)!);
    File.WriteAllText(delSrcFile, "brand-new-content");
    File.WriteAllText(delDstFile, "old");
    var delPlan = copy.Plan(new List<SourceRef> { new() { Url = delSrcDir } }, delDstDir, new CopyOptions());
    File.Delete(delDstFile);
    delPlan.SelectReplacements(new HashSet<string> { delDstFile });
    var delRecord = new CopyRecord { Title = delPlan.Title, Dest = delDstDir, Total = delPlan.Count, Writes = delPlan.Size };
    var delResult = copy.Copy(delPlan, new Gate(), delRecord, _ => { }, CancellationToken.None);
    Check(!File.Exists(delDstFile), "替换安全：目标被删除后未绕过安全流程写入");
    Check(delResult.Status == "复制有错误" && delResult.Progress.Failed >= 1,
        $"替换安全：目标已消失计为失败 -> {delResult.Status} / {delResult.Progress.Failed}");
    Check(!Directory.EnumerateDirectories(delDstDir, "DuoLinnk-stage-*").Any(), "替换安全：目标消失后无残留暂存目录");

    // 目标等长修改（大小不变）：执行前检测到修改时间与预检不一致，停止替换。
    var modSrcDir = Path.Combine(root, "repl-mod-src");
    var modDstDir = Path.Combine(root, "repl-mod-dst");
    var modDstFile = Path.Combine(modDstDir, "repl-mod-src", "same.txt");
    Directory.CreateDirectory(modSrcDir);
    Directory.CreateDirectory(Path.GetDirectoryName(modDstFile)!);
    File.WriteAllText(Path.Combine(modSrcDir, "same.txt"), "AAAAAAAAAA");
    File.WriteAllText(modDstFile, "BBBBBBBBBB");
    File.SetLastWriteTimeUtc(modDstFile, DateTime.UtcNow - TimeSpan.FromSeconds(30));
    var modPlan = copy.Plan(new List<SourceRef> { new() { Url = modSrcDir } }, modDstDir, new CopyOptions());
    File.WriteAllText(modDstFile, "CCCCCCCCCC");
    modPlan.SelectReplacements(new HashSet<string> { modDstFile });
    var modRecord = new CopyRecord { Title = modPlan.Title, Dest = modDstDir, Total = modPlan.Count, Writes = modPlan.Size };
    var modResult = copy.Copy(modPlan, new Gate(), modRecord, _ => { }, CancellationToken.None);
    Check(File.ReadAllText(modDstFile) == "CCCCCCCCCC", "替换安全：等长修改的目标未被覆盖");
    Check(modResult.Status == "复制有错误", $"替换安全：等长修改被识别并停止 -> {modResult.Status}");
    Check(modResult.Progress.Backups.Count == 0 && !Directory.GetFiles(modDstDir, "DuoLinnk-*.backup", SearchOption.AllDirectories).Any(),
        "替换安全：等长修改未产生备份文件");
    Check(!Directory.EnumerateDirectories(modDstDir, "DuoLinnk-stage-*").Any(), "替换安全：等长修改后无残留暂存目录");

    // 暂存期间目标被修改（等长改写内容）：提交前最后一次完整复核必须识别并停止。
    // 用 Gate 暂停 robocopy 制造暂存窗口：替换进入暂存阶段后暂停，改写目标，再恢复执行。
    var midSrcDir = Path.Combine(root, "repl-mid-src");
    var midDstDir = Path.Combine(root, "repl-mid-dst");
    var midDstFile = Path.Combine(midDstDir, "repl-mid-src", "big.bin");
    Directory.CreateDirectory(midSrcDir);
    Directory.CreateDirectory(Path.GetDirectoryName(midDstFile)!);
    Write(@"repl-mid-src\big.bin", 64_000_000);
    File.WriteAllText(midDstFile, new string('A', 64_000_000));
    File.SetLastWriteTimeUtc(midDstFile, DateTime.UtcNow - TimeSpan.FromSeconds(30));   // 拉开修改时间，避免「疑似相同」
    var midPlan = copy.Plan(new List<SourceRef> { new() { Url = midSrcDir } }, midDstDir, new CopyOptions());
    midPlan.SelectReplacements(new HashSet<string> { midDstFile });
    var midStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var midGate = new Gate();
    var midRecord = new CopyRecord { Title = midPlan.Title, Dest = midDstDir, Total = midPlan.Count, Writes = midPlan.Size };
    var midTask = Task.Run(() => copy.Copy(midPlan, midGate, midRecord, p =>
    {
        if (p.File == "big.bin") midStarted.TrySetResult(true);
    }, CancellationToken.None));
    Check(midStarted.Task.Wait(30000), "替换安全：暂存窗口用例已进入替换阶段");
    midGate.SetPaused(true);                                   // 立即暂停：robocopy 被挂起，或在提交前检查点等待
    File.WriteAllText(midDstFile, new string('Z', 64_000_000)); // 等长改写目标内容
    midGate.SetPaused(false);                                  // 恢复，让暂存完成并走到提交前复核
    var midResult = midTask.Result;
    Check(File.ReadAllText(midDstFile) == new string('Z', 64_000_000),
        "替换安全：暂存期间被修改的目标未被覆盖");
    Check(midResult.Status == "复制有错误" && midResult.Progress.Failed >= 1,
        $"替换安全：暂存期间修改被识别 -> {midResult.Status} / {midResult.Progress.Failed}");
    Check(midResult.Progress.Backups.Count == 0 && !Directory.GetFiles(midDstDir, "DuoLinnk-*.backup", SearchOption.AllDirectories).Any(),
        "替换安全：暂存期间修改未产生备份文件");
    Check(!Directory.EnumerateDirectories(midDstDir, "DuoLinnk-stage-*", SearchOption.AllDirectories).Any(),
        "替换安全：暂存期间修改后无残留暂存目录");

    // 批量替换 100 个文件：全部成功且无残留暂存空目录。
    var bulkSrcDir = Path.Combine(root, "repl-bulk-src");
    var bulkDstDir = Path.Combine(root, "repl-bulk-dst");
    Directory.CreateDirectory(bulkSrcDir);
    Directory.CreateDirectory(Path.Combine(bulkDstDir, "repl-bulk-src"));
    for (var i = 0; i < 100; i++)
    {
        File.WriteAllText(Path.Combine(bulkSrcDir, "f" + i + ".txt"), "new-" + i);
        File.WriteAllText(Path.Combine(bulkDstDir, "repl-bulk-src", "f" + i + ".txt"), "old");
    }
    var bulkPlan = copy.Plan(new List<SourceRef> { new() { Url = bulkSrcDir } }, bulkDstDir, new CopyOptions());
    var bulkTargets = bulkPlan.Items.Where(i => i.Replaceable).Select(i => i.Dst).ToHashSet();
    Check(bulkTargets.Count == 100, $"批量替换：100 项可替换 -> {bulkTargets.Count}");
    bulkPlan.SelectReplacements(bulkTargets);
    var bulkRecord = new CopyRecord { Title = bulkPlan.Title, Dest = bulkDstDir, Total = bulkPlan.Count, Writes = bulkPlan.Size };
    var bulkResult = copy.Copy(bulkPlan, new Gate(), bulkRecord, _ => { }, CancellationToken.None);
    Check(bulkResult.Status == "复制完成" && bulkResult.Progress.Backups.Count == 100,
        $"批量替换：100 项完成 -> {bulkResult.Status} / 备份 {bulkResult.Progress.Backups.Count}");
    Check(!Directory.EnumerateDirectories(bulkDstDir, "DuoLinnk-stage-*", SearchOption.AllDirectories).Any(),
        "批量替换：无残留暂存目录");
    Check(File.ReadAllText(Path.Combine(bulkDstDir, "repl-bulk-src", "f0.txt")) == "new-0", "批量替换：内容已更新");

    // 预检时存在的目标目录被同卷其他目录替换：停止受影响分支，其余项目继续。
    var swapSrcDir = Path.Combine(root, "repl-swap-src");
    var swapDstDir = Path.Combine(root, "repl-swap-dst");
    Directory.CreateDirectory(Path.Combine(swapSrcDir, "gone"));
    Directory.CreateDirectory(Path.Combine(swapSrcDir, "kept"));
    File.WriteAllText(Path.Combine(swapSrcDir, "gone", "g.txt"), "gone-new");
    File.WriteAllText(Path.Combine(swapSrcDir, "kept", "k.txt"), "kept-new");
    Directory.CreateDirectory(Path.Combine(swapDstDir, "repl-swap-src", "gone"));   // 目标侧目录预检时已存在（空）
    Directory.CreateDirectory(Path.Combine(swapDstDir, "repl-swap-src", "kept"));
    var swapPlan = copy.Plan(new List<SourceRef> { new() { Url = swapSrcDir } }, swapDstDir, new CopyOptions());
    var swapGoneDst = Path.Combine(swapDstDir, "repl-swap-src", "gone");
    Directory.Delete(swapGoneDst);                       // 预检后删除并重建同名目录 → 身份键变化
    Directory.CreateDirectory(swapGoneDst);
    var swapRecord = new CopyRecord { Title = swapPlan.Title, Dest = swapDstDir, Total = swapPlan.Count, Writes = swapPlan.Size };
    var swapResult = copy.Copy(swapPlan, new Gate(), swapRecord, _ => { }, CancellationToken.None);
    Check(!File.Exists(Path.Combine(swapGoneDst, "g.txt")), "目录身份：被替换目录中的文件未写入");
    Check(File.Exists(Path.Combine(swapDstDir, "repl-swap-src", "kept", "k.txt")), "目录身份：未受影响的项目继续执行");
    Check(swapRecord.Notes.Any(n => n.Contains("已被替换")), "目录身份：备注说明目录已被替换");
    Check(swapResult.Status == "复制有错误" && swapResult.Progress.Failed >= 1,
        $"目录身份：被替换目录计为失败 -> {swapResult.Status} / {swapResult.Progress.Failed}");

    // 预检时不存在的目录在执行前出现：不使用后来出现的目录。
    var appearSrcDir = Path.Combine(root, "repl-appear-src");
    var appearDstDir = Path.Combine(root, "repl-appear-dst");
    Directory.CreateDirectory(appearSrcDir);
    File.WriteAllText(Path.Combine(appearSrcDir, "f.txt"), "appear-new");
    Directory.CreateDirectory(appearDstDir);
    var appearPlan = copy.Plan(new List<SourceRef> { new() { Url = appearSrcDir } }, appearDstDir, new CopyOptions());
    Directory.CreateDirectory(Path.Combine(appearDstDir, "repl-appear-src"));   // 执行前外部出现
    var appearRecord = new CopyRecord { Title = appearPlan.Title, Dest = appearDstDir, Total = appearPlan.Count, Writes = appearPlan.Size };
    var appearResult = copy.Copy(appearPlan, new Gate(), appearRecord, _ => { }, CancellationToken.None);
    Check(!File.Exists(Path.Combine(appearDstDir, "repl-appear-src", "f.txt")), "目录身份：预检后出现的目录未被使用");
    Check(appearRecord.Notes.Any(n => n.Contains("预检后新出现")), "目录身份：备注说明目录是预检后新出现的");
    Check(appearResult.Status == "复制有错误" && appearResult.Progress.Failed >= 1,
        $"目录身份：使用新出现目录的任务计为失败 -> {appearResult.Status} / {appearResult.Progress.Failed}");

    // 提交阶段失败（测试钩子注入）：备份已落地，恢复记录必须保留，不完整的运行状态不得覆盖它。
    var hookSrcDir = Path.Combine(root, "repl-hook-src");
    var hookDstDir = Path.Combine(root, "repl-hook-dst");
    var hookDstFile = Path.Combine(hookDstDir, "repl-hook-src", "h.txt");
    Directory.CreateDirectory(hookSrcDir);
    Directory.CreateDirectory(Path.GetDirectoryName(hookDstFile)!);
    File.WriteAllText(Path.Combine(hookSrcDir, "h.txt"), "hook-new");
    File.WriteAllText(hookDstFile, "hook-old");
    File.SetLastWriteTimeUtc(hookDstFile, DateTime.UtcNow - TimeSpan.FromSeconds(30));   // 避免被分类为「疑似相同」
    var hookPlan = copy.Plan(new List<SourceRef> { new() { Url = hookSrcDir } }, hookDstDir, new CopyOptions());
    hookPlan.SelectReplacements(new HashSet<string> { hookDstFile });
    CopyEngine.TestAfterBackup = (_, _) => { CopyEngine.TestAfterBackup = null; throw new Failure("注入的提交阶段失败"); };
    var hookRecord = new CopyRecord { Title = hookPlan.Title, Dest = hookDstDir, Total = hookPlan.Count, Writes = hookPlan.Size };
    CopyResult hookResult;
    try { hookResult = copy.Copy(hookPlan, new Gate(), hookRecord, _ => { }, CancellationToken.None); }
    finally { CopyEngine.TestAfterBackup = null; }
    Check(hookResult.Status == "需要恢复", $"恢复保护：提交失败标记需要恢复 -> {hookResult.Status}");
    Check(hookRecord.Backups.Count == 1 && File.Exists(hookRecord.Backups[0]),
        $"恢复保护：恢复记录保留备份 -> {hookRecord.Backups.Count}");
    Check(File.ReadAllText(hookRecord.Backups[0]) == "hook-old", "恢复保护：备份中是未修改的原件");
    Check(!File.Exists(hookDstFile), "恢复保护：目标位置等待恢复，未被其他内容占用");
    Check(hookResult.Progress.Backups.Count == 1, $"恢复保护：运行状态与恢复记录一致 -> {hookResult.Progress.Backups.Count}");
    Check(!Directory.EnumerateDirectories(hookDstDir, "DuoLinnk-stage-*", SearchOption.AllDirectories).Any(),
        "恢复保护：失败后无残留暂存目录");

    // 来源被锁定导致替换暂存失败：robocopy 退出码汇入结果，恢复记录完整撤回。
    var lock2SrcDir = Path.Combine(root, "repl-lock-src");
    var lock2DstDir = Path.Combine(root, "repl-lock-dst");
    Directory.CreateDirectory(lock2SrcDir);
    Directory.CreateDirectory(Path.Combine(lock2DstDir, "repl-lock-src"));
    File.WriteAllText(Path.Combine(lock2SrcDir, "r.txt"), "lock-new");
    var lock2DstFile = Path.Combine(lock2DstDir, "repl-lock-src", "r.txt");
    File.WriteAllText(lock2DstFile, "lock-old");
    File.SetLastWriteTimeUtc(lock2DstFile, DateTime.UtcNow - TimeSpan.FromSeconds(30));   // 避免被分类为「疑似相同」
    var lock2Plan = copy.Plan(new List<SourceRef> { new() { Url = lock2SrcDir } }, lock2DstDir, new CopyOptions());
    lock2Plan.SelectReplacements(new HashSet<string> { lock2DstFile });
    var lock2Record = new CopyRecord { Title = lock2Plan.Title, Dest = lock2DstDir, Total = lock2Plan.Count, Writes = lock2Plan.Size };
    using (new FileStream(Path.Combine(lock2SrcDir, "r.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var lock2Result = copy.Copy(lock2Plan, new Gate(), lock2Record, _ => { }, CancellationToken.None);
        Check(lock2Result.ExitCode >= 8, $"恢复保护：替换阶段退出码汇入结果 -> {lock2Result.ExitCode}");
        Check(lock2Result.Status == "复制有错误" && lock2Result.Progress.Failed >= 1,
            $"恢复保护：暂存失败计为复制有错误 -> {lock2Result.Status}");
        Check(lock2Record.Backups.Count == 0 && File.ReadAllText(lock2DstFile) == "lock-old",
            $"恢复保护：暂存失败后恢复记录撤回，目标原样 -> {lock2Record.Backups.Count}");
    }

    // 来源被独占锁定：robocopy 退出码 ≥ 8 必须反映到最终状态，不得显示复制完成。
    var lockSrcDir = Path.Combine(root, "lock-src");
    var lockDstDir = Path.Combine(root, "lock-dst");
    Directory.CreateDirectory(lockSrcDir);
    Directory.CreateDirectory(lockDstDir);
    var lockSrcA = Path.Combine(lockSrcDir, "a.txt");
    File.WriteAllText(lockSrcA, "alpha");
    var lockPlan = copy.Plan(new List<SourceRef> { new() { Url = lockSrcDir } }, lockDstDir, new CopyOptions());
    using (new FileStream(lockSrcA, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var lockRecord = new CopyRecord { Title = lockPlan.Title, Dest = lockDstDir, Total = lockPlan.Count, Writes = lockPlan.Size };
        var lockResult = copy.Copy(lockPlan, new Gate(), lockRecord, _ => { }, CancellationToken.None);
        Check(lockResult.ExitCode >= 8, $"失败状态：robocopy 退出码 {lockResult.ExitCode} ≥ 8");
        Check(lockResult.Status == "复制有错误", $"失败状态：robocopy 失败不得显示复制完成 -> {lockResult.Status}");
    }

    // ── 历史存储保护 ──
    Section("历史存储损坏保护");
    var dataDir = Prefs.Dir;
    File.WriteAllText(Path.Combine(dataDir, "tasks.json"), "{ 这不是合法 JSON ");
    var loadedJobs = Store.LoadJobs();
    Check(loadedJobs.Count == 0, "损坏保护：读取失败返回空且不抛出");
    var corruptFiles = Directory.GetFiles(dataDir, "tasks.json.corrupt-*");
    Check(corruptFiles.Length == 1, "损坏保护：损坏文件已改名保留");
    Store.SaveJob(new Job { Status = "第一条" });
    Check(!File.Exists(Path.Combine(dataDir, "tasks.json")) || File.Exists(corruptFiles[0]), "损坏保护：写入不动损坏备份");
    Store.SaveJob(new Job { Status = "第二条" });
    Check(File.Exists(Path.Combine(dataDir, "tasks.json.bak")), "损坏保护：覆盖前保留上一份 .bak");
    Check(Store.LoadJobs().Count == 2, "损坏保护：恢复后可正常读写");

    // ── 取消保留进度 ──
    Section("取消 保留已完成进度");
    var cancelSrc = Path.Combine(root, "cancelsrc");
    Directory.CreateDirectory(cancelSrc);
    for (var i = 0; i < 10000; i++) File.WriteAllBytes(Path.Combine(cancelSrc, "f" + i + ".txt"), new byte[8]);
    var cancelDest = Path.Combine(root, "canceldest");
    Directory.CreateDirectory(cancelDest);
    var cancelEngine = new LinkEngine();
    var cancelPlan = cancelEngine.Plan(new List<SourceRef> { new() { Url = cancelSrc } }, cancelDest, false, false);
    var cancelCts = new CancellationTokenSource();
    var cancelGate = new Gate { Token = cancelCts.Token };
    var cancelledSignal = new ManualResetEventSlim(false);
    var cancelJob = cancelEngine.Execute(cancelPlan, cancelGate, null, p =>
    {
        if (p.Done >= 500) { cancelCts.Cancel(); cancelledSignal.Set(); }
    }, null);
    cancelledSignal.Wait(5000);
    Check(cancelJob.Status == "已取消", "取消：任务状态为已取消 -> " + cancelJob.Status);
    var madeCount = cancelJob.Entries.Count(e => e.Result == "已创建");
    Check(madeCount > 0 && madeCount < 10000, $"取消：保留已完成 {madeCount} 项（0 < made < 10000）");
    var savedJob = Store.LoadJobs().FirstOrDefault(j => j.Id == cancelJob.Id);
    Check(savedJob != null && savedJob.Entries.Count(e => e.Result == "已创建") == madeCount,
        "取消：实际进度已持久化到历史库");

    // ── 转换日志保存失败时中止 ──
    Section("转换 记录保存失败即中止");
    var blockedDir = Path.Combine(root, "blocked-data");
    File.WriteAllText(blockedDir, "占据路径，使 CreateDirectory 失败");
    Environment.SetEnvironmentVariable("DUOLINNK_DATA_DIR", blockedDir);
    var dest3 = Path.Combine(root, "dest3");
    Directory.CreateDirectory(Path.Combine(dest3, "纪录片"));
    var clashFile = Path.Combine(dest3, "纪录片", "海边.txt");
    File.Copy(a, clashFile);
    var plan4 = engine.Plan(sources, dest3, false, false);
    var clash4 = plan4.Entries.First(e => e.Dst.EndsWith("海边.txt"));
    var cmp4 = engine.CompareLink(clash4, plan4.DestKey);
    Check(cmp4.Equal, "转换前置：同名同内容可转换");
    var before = File.ReadAllText(clashFile);
    var badJob = engine.Execute(plan4, new Gate(), new Dictionary<string, LinkComparison> { [clash4.Dst] = cmp4 }, null, null);
    var badEntry = badJob.Entries.First(e => e.Dst == clash4.Dst);
    Check(badEntry.Result.Contains("历史记录保存失败"), "转换：记录保存失败即中止 -> " + badEntry.Result);
    Check(badEntry.LinkBackup == null && File.Exists(clashFile) && badEntry.Conversion == null,
        "转换：未产生备份，目标文件仍在");
    Check(File.ReadAllText(clashFile) == before, "转换：目标内容未被改动");
    Environment.SetEnvironmentVariable("DUOLINNK_DATA_DIR", Path.Combine(root, "data"));
}
catch (Exception ex)
{
    Console.WriteLine("\n异常: " + ex);
    failures++;
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}
Console.WriteLine(failures == 0 ? "\n全部通过" : $"\n失败 {failures} 项");
return failures == 0 ? 0 : 1;
