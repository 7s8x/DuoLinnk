using System.Diagnostics;
using System.IO;
using System.Text;

namespace DuoLinnk.Core;

public sealed class CopyResult
{
    public CopyProgress Progress { get; set; } = new();
    public bool Cancelled { get; set; }
    public int ExitCode { get; set; }
    public string Status { get; set; } = "复制完成";
}

/// <summary>复制引擎：C# 负责预检与分类，实际写入全部由 robocopy 完成。</summary>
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
        public string? Filter;
        public bool Recursive;
    }

    private static string Quote(string path)
    {
        var p = path.Length > 3 ? path.TrimEnd('\\') : path;
        if (p.EndsWith(":\\")) p += "\\";
        return "\"" + p + "\"";
    }

    /// <summary>生成传给 robocopy.exe 的参数（不含程序名）。</summary>
    public static string BuildArgs(CopyOptions o, string srcDir, string dstDir, string? filter, bool recursive, string logPath)
    {
        var parts = new List<string> { Quote(srcDir), Quote(dstDir) };
        if (filter != null) parts.Add("\"" + filter + "\"");
        if (recursive) parts.Add("/E");
        parts.Add(o.Preserve ? "/COPY:DAT" : "/COPY:D");
        if (recursive) parts.Add(o.Preserve ? "/DCOPY:DAT" : "/DCOPY:D");
        parts.Add("/R:" + (o.Retry ? Math.Clamp(o.Retries, 0, 20) : 0));
        parts.Add("/W:" + (o.Retry ? Math.Clamp(o.WaitSeconds, 0, 60) : 0));
        if (recursive && o.Threads > 1) parts.Add("/MT:" + Math.Clamp(o.Threads, 1, 128));
        if (o.Resume) parts.Add("/Z");
        if (o.SkipHidden) parts.Add("/XA:H");
        // 只复制目标缺少的文件：任何已存在的同名文件一律不覆盖。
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

    /// <summary>给「高级选项」展示的命令行示例。</summary>
    public static string PreviewCommand(CopyPlan plan)
    {
        if (plan.Sources.Count == 0) return "";
        var source = plan.Sources[0];
        var dir = Fs.IsDir(source.Url);
        var srcDir = dir ? source.Url : Fs.Parent(source.Url);
        var dstDir = dir ? Path.Combine(plan.Dest, source.Prefix, Fs.Leaf(source.Url))
                         : (source.Prefix.Length > 0 ? Path.Combine(plan.Dest, source.Prefix) : plan.Dest);
        return "robocopy " + BuildArgs(plan.Options, srcDir, dstDir, dir ? null : Fs.Leaf(source.Url), dir,
            Path.Combine(Path.GetTempPath(), "duolinnk-robocopy.log"));
    }

    public CopyResult Copy(CopyPlan plan, Gate gate, CopyRecord record, Action<CopyProgress> update, CancellationToken token)
    {
        var destFact = Fs.FactOf(plan.Dest);
        if (destFact == null || !destFact.Dir || destFact.Key != plan.DestKey || Fs.VolumeId(plan.Dest) != plan.VolumeId)
            throw new Failure("目标卷已变化");
        if (plan.Free.HasValue && plan.Writes > plan.Free.Value) throw new Failure("目标空间不足");

        var state = new CopyProgress();
        var result = new CopyResult { Progress = state };
        var runs = new List<Run>();
        foreach (var source in plan.Sources)
        {
            var isDir = Fs.IsDir(source.Url);
            var dstDir = source.Prefix.Length > 0 ? Path.Combine(plan.Dest, source.Prefix) : plan.Dest;
            if (isDir)
                runs.Add(new Run { SrcDir = source.Url, DstDir = Path.Combine(dstDir, Fs.Leaf(source.Url)), Recursive = true });
            else
                runs.Add(new Run { SrcDir = Fs.Parent(source.Url), DstDir = dstDir, Filter = Fs.Leaf(source.Url), Recursive = false });
        }
        var replacements = plan.Items.Where(i => i.Replace).ToList();
        var pending = plan.Items.Where(i => i.Pending).ToList();
        var roots = RootsOf(runs.Select(r => r.DstDir));
        var (baseBytes, baseFiles) = Measure(roots);
        var logs = new List<string>();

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
            foreach (var run in runs)
            {
                gate.Checkpoint();
                state.File = (run.Filter ?? Fs.Leaf(run.SrcDir)) + " → " + Fs.Leaf(run.DstDir);
                var logPath = Path.Combine(Path.GetTempPath(), "duolinnk-robocopy-" + Guid.NewGuid().ToString("N") + ".log");
                var args = BuildArgs(plan.Options, run.SrcDir, run.DstDir, run.Filter, run.Recursive, logPath);
                var (exit, cancelled) = RunRobocopy(args, gate, token, () =>
                {
                    var (bytes, files) = Measure(roots);
                    state.Transferred = Math.Max(0, bytes - baseBytes);
                    state.Logical = Math.Min(plan.Writes, state.Transferred);
                    state.Finished = (int)Math.Min(pending.Count, Math.Max(0, files - baseFiles));
                    Report();
                });
                result.ExitCode = exit;
                if (exit >= 8)
                {
                    var detail = LogTail(logPath);
                    if (detail.Length > 0) logs.Add(detail);
                }
                Fs.TryDelete(logPath);
                if (cancelled)
                {
                    result.Cancelled = true;
                    token.ThrowIfCancellationRequested();
                }
            }

            // 已确认替换的文件：先备份原文件，再用 robocopy 写入新副本。
            foreach (var item in replacements)
            {
                gate.Checkpoint();
                state.File = Fs.Leaf(item.Src);
                Report();
                try
                {
                    var srcFact = Fs.FactOf(item.Src);
                    if (srcFact == null || !srcFact.File || srcFact.Key != item.Key) throw new Failure("来源已变化");
                    var dstFact = Fs.FactOf(item.Dst);
                    if (dstFact == null || !dstFact.File || dstFact.Key != item.TargetKey || dstFact.Size != item.TargetSize) throw new Failure("目标已变化");

                    var dir = Fs.Parent(item.Dst);
                    var backup = Path.Combine(dir, "DuoLinnk-" + Guid.NewGuid().ToString("N").ToUpperInvariant() + ".backup");
                    if (!Fs.MoveNoClobber(item.Dst, backup, out var code)) throw new Failure("无法安全备份，已停止替换 · " + Fs.ErrorText(code));
                    var moved = Fs.FactOf(backup);
                    if (moved == null || moved.Key != item.TargetKey)
                    {
                        if (!Fs.Exists(item.Dst)) Fs.MoveNoClobber(backup, item.Dst, out _);
                        throw new Failure("目标已变化");
                    }

                    var logPath = Path.Combine(Path.GetTempPath(), "duolinnk-robocopy-" + Guid.NewGuid().ToString("N") + ".log");
                    var args = BuildArgs(plan.Options, Fs.Parent(item.Src), dir, Fs.Leaf(item.Src), false, logPath);
                    var (exit, cancelled) = RunRobocopy(args, gate, token, null);
                    var tail = LogTail(logPath, 200);
                    Fs.TryDelete(logPath);
                    if (cancelled)
                    {
                        var now = Fs.FactOf(item.Dst);
                        if (now == null || now.Key != item.Key) Fs.MoveNoClobber(backup, item.Dst, out _);
                        token.ThrowIfCancellationRequested();
                    }
                    var written = Fs.FactOf(item.Dst);
                    var ok = exit < 8 && written != null && written.File && written.Size == item.Size;
                    if (ok)
                    {
                        state.Backups.Add(backup);
                        state.BackupTargets.Add(item.Dst);
                        state.Logical += item.Size;
                        state.Transferred += item.Size;
                    }
                    else
                    {
                        if (!Fs.Exists(item.Dst)) Fs.MoveNoClobber(backup, item.Dst, out _);
                        throw new Failure(exit >= 8 ? (tail.Length > 0 ? "robocopy 未能写入 · " + tail : "robocopy 未能写入") : "写入后的文件与来源大小不符");
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    state.Note(item.Dst + " · " + ex.Message);
                }
                Report();
            }
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
        }

        // 以落地结果为准统计完成与失败
        state.Finished = 0;
        state.Failed = 0;
        long doneBytes = 0;
        foreach (var item in pending)
        {
            var now = Fs.FactOf(item.Dst);
            var ok = now != null && now.File && now.Size == item.Size && (!item.Replace || now.Key != item.TargetKey);
            if (ok) { state.Finished++; doneBytes += item.Size; }
            else state.Failed++;
        }
        state.Directories = plan.Items.Count(i => i.Dir && i.Status == "目录" && Fs.IsDir(i.Dst));
        state.Logical = Math.Min(plan.Size, doneBytes);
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
