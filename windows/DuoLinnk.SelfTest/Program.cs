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

    // 命令行参数检查
    var cmdArgs = CopyEngine.BuildArgs(new CopyOptions(), copySrc, Path.Combine(copyDest, "资料"), null, true, @"C:\temp\log.log");
    Check(cmdArgs.Contains("/XC /XN /XO") && cmdArgs.Contains("/E") && cmdArgs.Contains("/UNILOG:") && cmdArgs.Contains("/MT:8"), "参数：/E /XC /XN /XO /MT /UNILOG");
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
