using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DuoLinnk.Core;

public sealed class CopyResult
{
    public CopyProgress Progress { get; set; } = new();
    public bool Cancelled { get; set; }
    public int ExitCode { get; set; }
    public string Status { get; set; } = "复制完成";
}

/// <summary>复制引擎：C# 负责预检与分类并生成计划，实际写入全部由 robocopy 按计划清单完成。</summary>
public sealed class CopyEngine
{
    public Action<string> Progress { get; }
    public CopyEngine(Action<string>? progress = null) => Progress = progress ?? (_ => { });

    // ───────────────────────────── 预检 ─────────────────────────────

    public CopyPlan Plan(List<SourceRef> sources, string dest, CopyOptions options, CancellationToken token = default)
    {
        if (sources.Count == 0) throw new Failure("请先添加来源");
        dest = Fs.Norm(dest);
        var destFact = Fs.FactOf(dest);
        if (destFact == null || !destFact.Dir) throw new Failure("请选择已存在且可写的目标文件夹");
        if (!Fs.Writable(dest)) throw new Failure("目标卷只读或目录不可写");

        var plan = new CopyPlan
        {
            Sources = sources.Select(s => new SourceRef { Url = Fs.Norm(s.Url), Prefix = s.Prefix }).ToList(),
            Dest = dest, DestKey = destFact.Key, VolumeId = Fs.VolumeId(dest), Options = options.Clone(),
            Free = Fs.FreeSpace(dest), Network = Fs.IsNetwork(dest)
        };

        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in plan.Sources)
        {
            var u = source.Url;
            if (!Fs.Exists(u)) throw new Failure("来源不可用 · " + u);
            if (Fs.IsNetwork(u)) plan.Network = true;
            if (!roots.Add(u)) throw new Failure("来源重复");
        }

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in plan.Sources)
        {
            token.ThrowIfCancellationRequested();
            var u = source.Url;
            var ancestor = Fs.Parent(u);
            while (!string.Equals(ancestor, Fs.Parent(ancestor), StringComparison.OrdinalIgnoreCase))
            {
                if (roots.Contains(ancestor)) throw new Failure("来源目录重叠");
                ancestor = Fs.Parent(ancestor);
            }

            var basePath = dest;
            foreach (var component in source.Prefix.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                basePath = Path.Combine(basePath, component);
                if (!targets.Add(basePath)) throw new Failure("多个来源指向相同目标，请分开创建");
                if (Fs.Exists(basePath) && !Fs.IsDir(basePath)) throw new Failure("目标路径被同名文件占用 · " + basePath);
                plan.Items.Add(new CopyItem { Src = u, Dst = basePath, Dir = true, Status = Fs.IsDir(basePath) ? "合并" : "目录" });
            }

            var top = Path.Combine(basePath, Fs.Leaf(u));
            if (Fs.Inside(top, u) || Fs.Inside(u, top)) throw new Failure("来源和目标重叠");

            LinkEngine.Walk(u, deep: true, skipHidden: options.SkipHidden, descend: _ => true, visit: (path, fact, reason) =>
            {
                var tail = path.Length > u.Length ? path[(u.Length + 1)..] : "";
                var target = tail.Length == 0 ? top : Path.Combine(top, tail);
                if (!targets.Add(target)) throw new Failure("多个来源指向相同目标，请分开创建");

                if (reason.Length > 0)
                {
                    plan.Items.Add(new CopyItem { Src = path, Dst = target, Dir = fact?.Dir ?? false, Status = reason });
                    return;
                }
                if (fact == null) return;

                if (fact.Dir)
                {
                    var old = Fs.FactOf(target);
                    string state;
                    if (old == null) { state = "目录"; plan.Folders++; }
                    else if (old.Special) state = "占位项目冲突";
                    else if (!old.Dir) state = "类型冲突";
                    else state = "合并";
                    plan.Items.Add(new CopyItem { Src = path, Dst = target, Dir = true, Status = state });
                    return;
                }

                var item = new CopyItem { Src = path, Dst = target, Key = fact.Key, Size = fact.Size, MtimeTicks = fact.MtimeTicks };
                var dst = Fs.FactOf(target);
                if (dst == null)
                {
                    item.Pending = true;
                    item.Status = options.Incremental ? "新增文件" : "待复制";
                    plan.Count++;
                    plan.Size += fact.Size;
                    plan.Writes += fact.Size;
                }
                else if (dst.Special || !dst.File)
                {
                    item.Status = dst.Dir ? "类型冲突" : "已跳过特殊项目";
                    plan.Skipped++;
                }
                else if (dst.Key == fact.Key)
                {
                    item.Status = "同一文件，已跳过";
                    plan.Skipped++;
                }
                else
                {
                    item.TargetKey = dst.Key;
                    item.TargetSize = dst.Size;
                    item.TargetMtimeTicks = dst.MtimeTicks;
                    item.TargetLinks = dst.Count;

                    if (!options.Incremental)
                    {
                        // 全部文件：只要目标已有同名文件，一律视为冲突，默认跳过。
                        item.Classification = "同名冲突";
                    }
                    else
                    {
                        var sameSize = dst.Size == fact.Size;
                        var delta = Math.Abs(dst.MtimeTicks - fact.MtimeTicks);
                        if (options.Strict && sameSize)
                        {
                            var sh = Fs.Sha256(path, token);
                            var th = Fs.Sha256(target, token);
                            item.SourceHash = sh;
                            item.TargetHash = th;
                            item.Classification = sh == th ? "内容相同" : "内容不同";
                        }
                        else if (sameSize && delta <= TimeSpan.TicksPerSecond * 2)
                        {
                            item.Classification = "疑似相同";
                        }
                        else if (sameSize)
                        {
                            item.Classification = fact.MtimeTicks > dst.MtimeTicks ? "来源较新" : "目标较新";
                        }
                        else
                        {
                            item.Classification = "大小不同";
                        }
                    }

                    item.Status = item.Classification;
                    item.Replaceable = item.Classification is not ("内容相同" or "疑似相同");
                    plan.Skipped++;
                }
                plan.Items.Add(item);
            }, token);
        }

        plan.Network = plan.Network || plan.Sources.Any(s => Fs.IsNetwork(s.Url));
        if (plan.Free.HasValue && plan.Writes > plan.Free.Value) plan.Blocked = "目标空间不足";
        return plan;
    }

    // ───────────────────────────── 执行 ─────────────────────────────

    private sealed class Run
    {
        public string SrcDir = "";
        public string DstDir = "";
        public List<CopyItem> Files = new();
        /// <summary>目录创建运行对应的计划项；非空表示该运行只负责创建目录。</summary>
        public CopyItem? DirItem;
    }

    private static string Quote(string path)
    {
        var p = path.Length > 3 ? path.TrimEnd('\\') : path;
        if (p.EndsWith(":\\")) p += "\\";
        return "\"" + p + "\"";
    }

    /// <summary>生成传给 robocopy.exe 的参数（不含程序名）。files 为空时仅创建目标目录（带一个必然不匹配的过滤名，避免复制来源内容）。</summary>
    public static string BuildArgs(CopyOptions o, string srcDir, string dstDir, IReadOnlyCollection<string> files, string logPath)
    {
        var parts = new List<string> { Quote(srcDir), Quote(dstDir) };
        if (files.Count == 0) parts.Add("\"__duolinnk__.nomatch\"");
        foreach (var name in files) parts.Add("\"" + name + "\"");
        parts.Add(o.Preserve ? "/COPY:DAT" : "/COPY:D");
        parts.Add(o.Preserve ? "/DCOPY:DAT" : "/DCOPY:D");
        parts.Add("/R:" + (o.Retry ? Math.Clamp(o.Retries, 0, 20) : 0));
        parts.Add("/W:" + (o.Retry ? Math.Clamp(o.WaitSeconds, 0, 60) : 0));
        if (files.Count >= 4 && o.Threads > 1) parts.Add("/MT:" + Math.Clamp(o.Threads, 1, 128));
        if (o.Resume) parts.Add("/Z");
        // 防覆盖：目标在预检后出现的同名文件一律不改写；预检范围之外的内容不跟随。
        parts.Add("/XC");
        parts.Add("/XN");
        parts.Add("/XO");
        parts.Add("/XJ");
        parts.Add("/NJH");
        parts.Add("/NJS");
        parts.Add("/NP");
        parts.Add("/NDL");
        parts.Add("/BYTES");
        parts.Add("/UNILOG:" + Quote(logPath));
        return string.Join(" ", parts);
    }

    /// <summary>给「高级选项」展示的命令行示例（按第一个来源目录的待复制文件分组）。</summary>
    public static string PreviewCommand(CopyPlan plan)
    {
        if (plan.Sources.Count == 0) return "";
        var source = plan.Sources[0];
        var dir = Fs.IsDir(source.Url);
        var srcDir = dir ? source.Url : Fs.Parent(source.Url);
        var dstDir = dir ? Path.Combine(plan.Dest, source.Prefix, Fs.Leaf(source.Url))
                         : (source.Prefix.Length > 0 ? Path.Combine(plan.Dest, source.Prefix) : plan.Dest);
        var names = plan.Items
            .Where(i => i.Pending && string.Equals(Fs.Parent(i.Src), srcDir, StringComparison.OrdinalIgnoreCase))
            .Select(i => Fs.Leaf(i.Src)).Take(3).ToList();
        if (plan.Items.Count(i => i.Pending) > names.Count) names.Add("…");
        return "robocopy " + BuildArgs(plan.Options, srcDir, dstDir, names, Path.Combine(Path.GetTempPath(), "duolinnk-robocopy.log"));
    }

    public CopyResult Copy(CopyPlan plan, Gate gate, CopyRecord record, Action<CopyProgress> update, CancellationToken token,
        Action<CopyRecord>? save = null)
    {
        var destFact = Fs.FactOf(plan.Dest);
        if (destFact == null || !destFact.Dir || destFact.Key != plan.DestKey || Fs.VolumeId(plan.Dest) != plan.VolumeId)
            throw new Failure("目标卷已变化");
        if (plan.Free.HasValue && plan.Writes > plan.Free.Value) throw new Failure("目标空间不足");

        var state = new CopyProgress();
        var result = new CopyResult { Progress = state };

        // 目录创建运行：保持预检顺序（父目录在前），只建目录不复制内容。
        var dirRuns = new List<Run>();
        foreach (var item in plan.Items)
        {
            if (item.Dir && item.Status == "目录" && !Fs.IsDir(item.Dst))
                dirRuns.Add(new Run { SrcDir = item.Src, DstDir = item.Dst, DirItem = item });
        }

        // 文件运行：按（来源目录 → 目标目录）分组，显式列出预检确认的文件名；分块避免命令行过长。
        var fileRuns = new List<Run>();
        var groups = new Dictionary<string, Run>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Items.Where(i => i.Pending))
        {
            var key = Fs.Parent(item.Src) + "\n" + Fs.Parent(item.Dst);
            if (!groups.TryGetValue(key, out var run))
            {
                run = new Run { SrcDir = Fs.Parent(item.Src), DstDir = Fs.Parent(item.Dst) };
                groups[key] = run;
            }
            run.Files.Add(item);
        }
        foreach (var group in groups.Values)
        {
            var chunk = new Run { SrcDir = group.SrcDir, DstDir = group.DstDir };
            var chars = 0;
            foreach (var item in group.Files)
            {
                var name = Fs.Leaf(item.Src);
                if (chunk.Files.Count >= 200 || (chars + name.Length > 6000 && chunk.Files.Count > 0))
                {
                    fileRuns.Add(chunk);
                    chunk = new Run { SrcDir = group.SrcDir, DstDir = group.DstDir };
                    chars = 0;
                }
                chunk.Files.Add(item);
                chars += name.Length + 4;
            }
            if (chunk.Files.Count > 0) fileRuns.Add(chunk);
        }

        var pending = plan.Items.Where(i => i.Pending).ToList();
        var replacements = plan.Items.Where(i => i.Replace).ToList();
        var roots = RootsOf(pending.Select(i => Fs.Parent(i.Dst)).Concat(dirRuns.Select(r => r.DstDir)));
        var logs = new List<string>();
        var clock = Stopwatch.StartNew();
        var nextSample = 0L;
        long doneBytes = 0;
        long doneFiles = 0;

        void Report()
        {
            update(new CopyProgress
            {
                File = state.File, Method = state.Method, Finished = state.Finished, Directories = state.Directories,
                Failed = state.Failed, Logical = state.Logical, Transferred = state.Transferred,
                Notes = new List<string>(state.Notes), Backups = new List<string>(state.Backups),
                BackupTargets = new List<string>(state.BackupTargets), Paused = gate.Paused, Cancelling = state.Cancelling
            });
        }

        Report();
        try
        {
            foreach (var run in dirRuns.Concat(fileRuns))
            {
                gate.Checkpoint();
                state.File = (run.DirItem != null ? "创建目录 " : "") +
                    Fs.Leaf(run.DirItem?.Src ?? run.SrcDir) + " → " + Fs.Leaf(run.DirItem?.Dst ?? run.DstDir);
                Report();

                var logPath = Path.Combine(Path.GetTempPath(), "duolinnk-robocopy-" + Guid.NewGuid().ToString("N") + ".log");
                List<string> names;
                if (run.DirItem != null)
                {
                    // 执行前复核来源目录仍在且不是重解析点。
                    var srcDirFact = Fs.FactOf(run.SrcDir);
                    if (srcDirFact == null || !srcDirFact.Dir || srcDirFact.Special)
                    {
                        state.Note(run.DstDir + " · 来源目录已变化，未创建");
                        Fs.TryDelete(logPath);
                        continue;
                    }
                    names = new List<string>();
                }
                else
                {
                    // 执行前复核每个文件的来源身份与大小，严格遵循预检范围。
                    names = new List<string>();
                    foreach (var item in run.Files)
                    {
                        var f = Fs.FactOf(item.Src);
                        if (f == null || !f.File || f.Key != item.Key || f.Size != item.Size)
                        {
                            state.Note(item.Dst + " · 来源已变化，未复制");
                            continue;
                        }
                        names.Add(Fs.Leaf(item.Src));
                    }
                    if (names.Count == 0)
                    {
                        Fs.TryDelete(logPath);
                        continue;
                    }
                }

                var consumed = 0L;
                var parsed = false;
                long? baseBytes = null;
                long baseFiles = 0;
                var runDoneBytes = 0L;
                var runDoneFiles = 0L;

                var args = BuildArgs(plan.Options, run.SrcDir, run.DstDir, names, logPath);
                var (exit, cancelled) = RunRobocopy(args, gate, token, () =>
                {
                    // 主进度：增量解析 robocopy UNILOG；解析无效时每 5 秒低频抽样兜底。
                    var (b, f) = ReadLogDelta(logPath, ref consumed);
                    if (b > 0 || f > 0 || consumed > 0) parsed = true;
                    if (parsed)
                    {
                        runDoneBytes = b;
                        runDoneFiles = f;
                    }
                    else if (clock.ElapsedMilliseconds >= nextSample)
                    {
                        nextSample = clock.ElapsedMilliseconds + 5000;
                        if (baseBytes == null) { var (bb, bf) = Measure(roots); baseBytes = bb; baseFiles = bf; }
                        var (cb, cf) = Measure(roots);
                        runDoneBytes = Math.Max(0, cb - baseBytes.Value);
                        runDoneFiles = Math.Max(0, cf - baseFiles);
                    }
                    state.Transferred = doneBytes + runDoneBytes;
                    state.Finished = (int)Math.Min(pending.Count, doneFiles + runDoneFiles);
                    state.Logical = Math.Min(plan.Writes, state.Transferred);
                    Report();
                });

                var (finalBytes, finalFiles) = ReadLogDelta(logPath, ref consumed);
                if (parsed || finalBytes > 0 || finalFiles > 0 || consumed > 0)
                {
                    doneBytes += Math.Max(runDoneBytes, finalBytes);
                    doneFiles += Math.Max(runDoneFiles, finalFiles);
                    state.Transferred = doneBytes;
                    state.Finished = (int)Math.Min(pending.Count, doneFiles);
                    state.Logical = Math.Min(plan.Writes, state.Transferred);
                }
                if (exit >= 8)
                {
                    var detail = LogTail(logPath);
                    logs.Add($"robocopy 退出码 {exit}" + (detail.Length > 0 ? " · " + detail : ""));
                }
                Fs.TryDelete(logPath);
                result.ExitCode = Math.Max(result.ExitCode, exit);
                if (cancelled)
                {
                    result.Cancelled = true;
                    token.ThrowIfCancellationRequested();
                }
            }

            // 已确认替换的文件：先把恢复信息写入复制记录并落盘，再把新副本写入独立暂存目录，校验通过后原子提交。
            foreach (var item in replacements)
            {
                gate.Checkpoint();
                state.File = Fs.Leaf(item.Src);
                Report();
                var backup = "";
                var stageDir = "";
                var journaled = false;
                try
                {
                    var srcFact = Fs.FactOf(item.Src);
                    if (srcFact == null || !srcFact.File || srcFact.Key != item.Key) throw new Failure("来源已变化");
                    var dstFact = Fs.FactOf(item.Dst);
                    if (dstFact == null || !dstFact.File || dstFact.Key != item.TargetKey || dstFact.Size != item.TargetSize) throw new Failure("目标已变化");

                    var dir = Fs.Parent(item.Dst);
                    var guid = Guid.NewGuid().ToString("N").ToUpperInvariant();
                    backup = Path.Combine(dir, "DuoLinnk-" + guid + ".backup");
                    stageDir = Path.Combine(dir, "DuoLinnk-stage-" + guid);

                    // 1) 移动原件之前先把恢复信息写入记录；保存失败立即中止，目标不做任何改动。
                    record.Backups.Add(backup);
                    record.BackupTargets.Add(item.Dst);
                    record.Notes.Insert(0, "准备替换 · " + item.Dst + " · 原件备份名 " + Path.GetFileName(backup));
                    if (save != null) save(record);
                    journaled = true;

                    // 2) 新文件先写入独立暂存目录，目标位置不出现半成品。
                    var logPath = Path.Combine(Path.GetTempPath(), "duolinnk-robocopy-" + Guid.NewGuid().ToString("N") + ".log");
                    var args = BuildArgs(plan.Options, Fs.Parent(item.Src), stageDir, new[] { Fs.Leaf(item.Src) }, logPath);
                    var (exit, cancelled) = RunRobocopy(args, gate, token, null);
                    var tail = LogTail(logPath, 200);
                    Fs.TryDelete(logPath);
                    if (cancelled) token.ThrowIfCancellationRequested();
                    var staged = Path.Combine(stageDir, Fs.Leaf(item.Src));
                    var stagedFact = Fs.FactOf(staged);
                    if (exit >= 8 || stagedFact == null || !stagedFact.File || stagedFact.Size != item.Size ||
                        (item.SourceHash != null && Fs.Sha256(staged, token) != item.SourceHash))
                        throw new Failure(exit >= 8
                            ? "robocopy 未能写入" + (tail.Length > 0 ? " · " + tail : "")
                            : "暂存副本与来源不符，已放弃替换");

                    // 3) 校验通过：备份原件，再原子提交替换。
                    gate.Checkpoint();
                    if (!Fs.MoveNoClobber(item.Dst, backup, out var code1)) throw new Failure("无法安全备份，已停止替换 · " + Fs.ErrorText(code1));
                    var moved = Fs.FactOf(backup);
                    if (moved == null || moved.Key != item.TargetKey)
                    {
                        if (!Fs.Exists(item.Dst)) Fs.MoveNoClobber(backup, item.Dst, out _);
                        throw new Failure("目标已变化");
                    }
                    if (!Fs.MoveNoClobber(staged, item.Dst, out var code2))
                    {
                        if (!Fs.Exists(item.Dst) && Fs.MoveNoClobber(backup, item.Dst, out _))
                        {
                            record.Backups.Remove(backup);
                            record.BackupTargets.Remove(item.Dst);
                            if (save != null) save(record);
                            throw new Failure("替换中断，已还原 · " + Fs.ErrorText(code2));
                        }
                        state.Backups.Add(backup);
                        state.BackupTargets.Add(item.Dst);
                        if (save != null) save(record);
                        throw new Failure("替换中断，原文件保留于 · " + backup);
                    }

                    // 4) 提交后复核内容与身份。
                    var written = Fs.FactOf(item.Dst);
                    var ok = written != null && written.File && written.Size == item.Size &&
                             (item.SourceHash == null || Fs.Sha256(item.Dst, token) == item.SourceHash);
                    if (!ok) throw new Failure("写入后的文件与来源不符，原件备份于 · " + backup);

                    state.Backups.Add(backup);
                    state.BackupTargets.Add(item.Dst);
                    state.Logical += item.Size;
                    state.Transferred += item.Size;
                    record.Notes.Insert(0, "已替换 · " + item.Dst + " · 原件备份 " + Path.GetFileName(backup));
                    if (save != null) save(record);
                }
                catch (OperationCanceledException)
                {
                    CleanupStage(stageDir);
                    if (journaled && backup.Length > 0)
                    {
                        if (!Fs.Exists(backup) && !Fs.Exists(item.Dst))
                        {
                            // 还没有动目标：撤回恢复记录。
                            record.Backups.Remove(backup);
                            record.BackupTargets.Remove(item.Dst);
                            if (save != null) save(record);
                        }
                        else if (!Fs.Exists(item.Dst) && Fs.Exists(backup) && Fs.MoveNoClobber(backup, item.Dst, out _))
                        {
                            record.Backups.Remove(backup);
                            record.BackupTargets.Remove(item.Dst);
                            if (save != null) save(record);
                        }
                        else if (Fs.Exists(backup))
                        {
                            state.Backups.Add(backup);
                            state.BackupTargets.Add(item.Dst);
                            if (save != null) save(record);
                        }
                    }
                    throw;
                }
                catch (Exception ex)
                {
                    CleanupStage(stageDir);
                    if (journaled && backup.Length > 0 && !Fs.Exists(backup) && !Fs.Exists(item.Dst))
                    {
                        record.Backups.Remove(backup);
                        record.BackupTargets.Remove(item.Dst);
                    }
                    state.Note(item.Dst + " · " + ex.Message);
                    if (journaled && save != null) save(record);
                }
                Report();
            }
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
        }

        // 以逐项核验的落地结果为准统计完成与失败；不依赖 robocopy 退出码或单一大小判断。
        state.Finished = 0;
        state.Failed = 0;
        long verifiedBytes = 0;
        foreach (var item in pending)
        {
            var now = Fs.FactOf(item.Dst);
            var ok = now != null && now.File && now.Size == item.Size &&
                     (!plan.Options.Preserve || MtimeClose(now, item)) &&
                     (item.SourceHash == null || Fs.Sha256(item.Dst, token) == item.SourceHash) &&
                     (!item.Replace || now.Key != item.TargetKey);
            if (ok) { state.Finished++; verifiedBytes += item.Size; }
            else { state.Failed++; state.Note(item.Dst + " · 未通过核验，请复核"); }
        }
        var plannedDirs = plan.Items.Count(i => i.Dir && i.Status == "目录");
        var missingDirs = plan.Items.Count(i => i.Dir && i.Status == "目录" && !Fs.IsDir(i.Dst));
        if (missingDirs > 0)
        {
            foreach (var item in plan.Items.Where(i => i.Dir && i.Status == "目录" && !Fs.IsDir(i.Dst)))
                state.Note(item.Dst + " · 目录未创建");
        }
        state.Directories = plannedDirs - missingDirs;
        state.Failed += missingDirs;
        state.Logical = Math.Min(plan.Size, verifiedBytes);
        state.Transferred = state.Logical;
        result.Status = result.Cancelled ? "已取消" : state.Failed > 0 ? "复制有错误" : "复制完成";
        state.Notes.InsertRange(0, logs);

        record.Status = result.Status;
        record.Files = state.Finished;
        record.Directories = state.Directories;
        record.Skipped = plan.Skipped;
        record.Failed = state.Failed;
        record.ExitCode = result.ExitCode;
        record.Backups = state.Backups.ToList();
        record.BackupTargets = state.BackupTargets.ToList();
        record.Notes = state.Notes.ToList();
        record.Detail = state.Notes.FirstOrDefault() ?? "";
        Report();
        return result;
    }

    private static void CleanupStage(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private static bool MtimeClose(Fact now, CopyItem item) =>
        item.MtimeTicks == 0 || now.MtimeTicks == 0 ||
        Math.Abs(now.MtimeTicks - item.MtimeTicks) <= TimeSpan.TicksPerSecond * 2;

    private static List<string> RootsOf(IEnumerable<string> targets)
    {
        var all = targets.Select(Fs.Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(t => !all.Any(o => !string.Equals(o, t, StringComparison.OrdinalIgnoreCase) && Fs.Inside(t, o))).ToList();
    }

    private static (long bytes, long files) Measure(List<string> roots)
    {
        long bytes = 0, files = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    try { bytes += new FileInfo(file).Length; files++; } catch { }
                }
            }
            catch { }
        }
        return (bytes, files);
    }

    private static readonly Regex CopyLogLine = new(
        @"^\s*(?:新文件|新目录|新额外文件|New File|New Dir|New Extra File)\s+(\d+)\s",
        RegexOptions.Compiled);

    /// <summary>增量读取 robocopy UNILOG（UTF-16），解析已完成文件的数量与字节数。consumed 为已解析的字节偏移。</summary>
    private static (long bytes, int files) ReadLogDelta(string logPath, ref long consumed)
    {
        try
        {
            if (!File.Exists(logPath)) return (0, 0);
            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= consumed) return (0, 0);
            stream.Seek(consumed, SeekOrigin.Begin);
            var rest = new byte[stream.Length - consumed];
            stream.ReadExactly(rest);
            var text = Encoding.Unicode.GetString(rest);
            var lineEnd = text.LastIndexOf('\n');
            if (lineEnd < 0) return (0, 0);
            consumed += (lineEnd + 1) * 2;   // UTF-16 每字符 2 字节，只解析完整行
            long bytes = 0;
            var files = 0;
            foreach (var line in text[..lineEnd].Split('\n'))
            {
                var match = CopyLogLine.Match(line);
                if (match.Success && long.TryParse(match.Groups[1].Value, out var size))
                {
                    bytes += size;
                    files++;
                }
            }
            return (bytes, files);
        }
        catch { return (0, 0); }
    }

    /// <summary>运行一次 robocopy，轮询进度，支持暂停（挂起进程）与取消（结束进程树）。</summary>
    private (int exitCode, bool cancelled) RunRobocopy(string args, Gate gate, CancellationToken token, Action? poll)
    {
        var psi = new ProcessStartInfo("robocopy.exe", args)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new Failure("无法启动 robocopy.exe");
        var drain = Task.Run(() => { try { process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd(); } catch { } });
        var suspended = false;
        var nextPoll = 0L;
        var clock = Stopwatch.StartNew();
        try
        {
            while (!process.WaitForExit(120))
            {
                if (token.IsCancellationRequested)
                {
                    if (suspended) { Native.NtResumeProcess(process.Handle); suspended = false; }
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { process.WaitForExit(3000); } catch { }
                    return (-1, true);
                }
                if (gate.Paused && !suspended)
                {
                    if (Native.NtSuspendProcess(process.Handle) == 0) suspended = true;
                }
                else if (!gate.Paused && suspended)
                {
                    Native.NtResumeProcess(process.Handle);
                    suspended = false;
                }
                if (!gate.Paused && clock.ElapsedMilliseconds >= nextPoll)
                {
                    nextPoll = clock.ElapsedMilliseconds + 420;
                    try { poll?.Invoke(); } catch { }
                }
            }
            if (suspended) Native.NtResumeProcess(process.Handle);
            process.WaitForExit();
            drain.Wait(1500);
            return (process.ExitCode, token.IsCancellationRequested);
        }
        finally
        {
            if (!process.HasExited) { try { process.Kill(entireProcessTree: true); } catch { } }
        }
    }

    private static string LogTail(string logPath, int max = 400)
    {
        try
        {
            if (!File.Exists(logPath)) return "";
            var lines = File.ReadAllLines(logPath, Encoding.Unicode)
                .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var errors = lines.Where(l => l.Contains("错误") || l.Contains("ERROR") || l.Contains("失败") || l.Contains("拒绝") || l.Contains("denied", StringComparison.OrdinalIgnoreCase)).ToList();
            var pick = errors.Count > 0 ? errors : lines;
            var text = string.Join(" · ", pick.TakeLast(3));
            return text.Length > max ? text[..max] : text;
        }
        catch { return ""; }
    }
}
