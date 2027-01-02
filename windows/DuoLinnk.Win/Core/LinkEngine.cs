using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace DuoLinnk.Core;

public sealed class RepairResult
{
    public Job Job { get; set; } = new();
    public int Count { get; set; }
    public List<string> Failed { get; set; } = new();
}

/// <summary>硬链接引擎：预检（只读）、创建、核验、补链与冲突转换。</summary>
public sealed class LinkEngine
{
    public Action<string> Progress { get; }

    public LinkEngine(Action<string>? progress = null) => Progress = progress ?? (_ => { });

    private static Job Clone(Job job) =>
        JsonSerializer.Deserialize<Job>(JsonSerializer.Serialize(job, Prefs.JsonOptions), Prefs.JsonOptions)!;

    private static string Leaf(string path) => Fs.Leaf(path);

    // ───────────────────────────── 预检 ─────────────────────────────

    public Job Plan(List<SourceRef> sources, string dest, bool skipHidden, bool stopOnConflict) =>
        Inventory(sources, dest, skipHidden, stopOnConflict, links: true);

    private Job Inventory(List<SourceRef> sources, string dest, bool skipHidden, bool stopOnConflict, bool links)
    {
        if (sources.Count == 0) throw new Failure("请先添加来源");
        dest = Fs.Norm(dest);
        var destFact = Fs.FactOf(dest);
        if (destFact == null || !destFact.Dir) throw new Failure("请选择已存在且可写的目标文件夹");
        if (!Fs.Writable(dest)) throw new Failure("目标卷只读或目录不可写");
        var destSerial = destFact.Key.Dev;

        var job = new Job
        {
            Sources = sources.Select(s => new SourceRef { Url = Fs.Norm(s.Url), Prefix = s.Prefix }).ToList(),
            Dest = dest,
            VolumeId = Fs.VolumeId(dest),
            DestKey = destFact.Key,
            SkipHidden = skipHidden ? true : null
        };

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prefixStates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in job.Sources)
        {
            var u = source.Url;
            var f = Fs.FactOf(u) ?? throw new Failure("来源不可用 · " + u);
            if (links && f.Key.Dev != destSerial) throw new Failure(Fs.ErrorText(17));
            if (Fs.Inside(dest, u)) throw new Failure("目标不能位于来源内");
            if (!roots.Add(u)) throw new Failure("来源重复");
            if (source.Prefix.StartsWith("\\") || source.Prefix.StartsWith("/") ||
                source.Prefix.Split('\\', '/').Any(p => p == "..")) throw new Failure("来源路径无效");
        }

        foreach (var source in job.Sources)
        {
            var u = source.Url;
            var ancestor = Fs.Parent(u);
            while (!string.Equals(ancestor, Fs.Parent(ancestor), StringComparison.OrdinalIgnoreCase))
            {
                if (roots.Contains(ancestor)) throw new Failure("来源目录重叠");
                ancestor = Fs.Parent(ancestor);
            }

            var basePath = dest;
            var prefixBlocked = false;
            foreach (var component in source.Prefix.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                basePath = Path.Combine(basePath, component);
                if (prefixStates.TryGetValue(basePath, out var prior))
                {
                    prefixBlocked = prior != "目录" && prior != "合并";
                    continue;
                }
                if (!targets.Add(basePath)) throw new Failure("多个来源指向相同目标，请分开创建");
                string state;
                Key? mergeKey = null;
                if (prefixBlocked) state = "上级目录冲突";
                else
                {
                    var old = Fs.FactOf(basePath);
                    if (old != null)
                    {
                        mergeKey = old.Key;
                        state = old.Dir ? (old.Special ? "占位项目冲突" : "合并") : "类型冲突";
                    }
                    else state = "目录";
                }
                prefixStates[basePath] = state;
                prefixBlocked = state != "目录" && state != "合并";
                job.Entries.Add(new Entry
                {
                    Src = u, Dst = basePath, Dir = true, Result = state,
                    TargetDirectoryKey = state == "合并" ? mergeKey : null
                });
            }

            var top = Path.Combine(basePath, Leaf(u));
            if (Fs.Inside(top, u) || Fs.Inside(u, top)) throw new Failure("来源和目标重叠");

            var duplicate = false;
            var blocked = new List<string>();
            Walk(u, deep: true, skipHidden: skipHidden, descend: _ => true, visit: (path, fact, reason) =>
            {
                var tail = path.Length > u.Length ? path[(u.Length + 1)..] : "";
                var target = tail.Length == 0 ? top : Path.Combine(top, tail);
                if (!targets.Add(target)) duplicate = true;

                var state = reason;
                Key? mergeKey = null;
                if (prefixBlocked || blocked.Any(b => Fs.Inside(target, b))) state = "上级目录冲突";
                if (state.Length == 0 && fact != null)
                {
                    var old = Fs.FactOf(target);
                    if (old != null)
                    {
                        if (old.Special) state = "占位项目冲突";
                        else if (old.Dir != fact.Dir) state = "类型冲突";
                        else if (fact.Dir) { state = "合并"; mergeKey = old.Key; }
                        else state = old.ConfirmedLink(fact) ? "已关联" : "同名冲突";
                    }
                    else
                    {
                        state = fact.Dir ? "目录" : "待创建";
                    }
                    if (fact.Dir && (state == "类型冲突" || state == "占位项目冲突")) blocked.Add(target);
                }
                job.Entries.Add(new Entry
                {
                    Src = path, Dst = target, Key = fact?.Key, Dir = fact?.Dir ?? false, Result = state,
                    TargetDirectoryKey = mergeKey,
                    LogicalBytes = links && fact?.File == true ? fact.Size : null
                });
            });

            if (duplicate) throw new Failure("多个来源指向相同目标，请分开创建");
        }

        if (stopOnConflict)
        {
            var clash = job.Entries.FirstOrDefault(e => e.Conflict);
            if (clash != null) throw new Failure($"{clash.Result} · 已停止预检 · {clash.Dst}");
        }
        return job;
    }

    /// <summary>深度优先遍历目录树（先序）。跳过隐藏项（可选）与重解析点。visit 回调中 reason 非空表示被跳过。</summary>
    internal static void Walk(string root, bool deep, bool skipHidden, Func<string, bool> descend,
        Action<string, Fact?, string> visit, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var initial = Fs.FactOf(root);
        if (initial == null) { visit(root, null, Fs.ErrorText(2)); return; }
        if (initial.Special) { visit(root, initial, "已跳过特殊项目"); return; }

        void VisitNode(string path, bool isRoot)
        {
            token.ThrowIfCancellationRequested();
            if (skipHidden && !isRoot && (Leaf(path).StartsWith('.') || Fs.Hidden(path))) return;
            var fact = Fs.FactOf(path);
            if (fact == null) { visit(path, null, Fs.ErrorText(2)); return; }
            if (fact.Special) { visit(path, fact, "已跳过特殊项目"); return; }
            if (!fact.Dir && !fact.File) { visit(path, fact, "已跳过特殊项目"); return; }
            if (!fact.Dir) { visit(path, fact, ""); return; }
            if (!isRoot && !deep) return;
            if (!descend(path)) return;
            visit(path, fact, "");
            string[] kids;
            try { kids = Directory.GetFileSystemEntries(path); }
            catch (Exception ex) { visit(path, fact, ex.Message); return; }
            Array.Sort(kids, StringComparer.OrdinalIgnoreCase);
            foreach (var kid in kids) VisitNode(kid, false);
        }

        VisitNode(root, true);
    }

    // ───────────────────────────── 创建 ─────────────────────────────

    public Job Execute(Job plan, Gate gate, Dictionary<string, LinkComparison>? approved = null,
        Action<LinkProgress>? update = null, Action<Job>? save = null, bool record = true)
    {
        approved ??= new Dictionary<string, LinkComparison>();
        update ??= _ => { };
        save ??= _ => { };

        var job = Clone(plan);
        var destFact = Fs.FactOf(job.Dest);
        if (destFact == null || !destFact.Dir || destFact.Key != job.DestKey || Fs.VolumeId(job.Dest) != job.VolumeId)
            throw new Failure("目标卷已变化");

        job.Status = "中断";
        var watch = Stopwatch.StartNew();
        var lastReport = 0L;
        var lastSave = 0L;
        // record=false 时不落盘；返回 false 表示历史库写入失败，转换类操作必须据此中止。
        bool persist(Job snapshot)
        {
            if (!record) return true;
            try { Store.SaveJob(snapshot); return true; }
            catch { return false; }
        }

        var sample = new LinkProgress();
        var parents = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase) { [job.Dest] = job.DestKey };
        var errors = 0;

        try
        {
            gate.Checkpoint();
            persist(job);

            for (var i = 0; i < job.Entries.Count; i++)
            {
                gate.Checkpoint();
                var e = job.Entries[i];
                sample.Current = Leaf(e.Src);
                if (gate.Token.IsCancellationRequested) break;

                var conversion = e.Result == "同名冲突" && approved.TryGetValue(e.Dst, out var c) ? c : null;
                if (conversion != null || e.Result is "目录" or "待创建" or "合并" or "已关联")
                {
                    try
                    {
                        var parentPath = Fs.Parent(e.Dst);
                        if (!parents.TryGetValue(parentPath, out var parentKey)) throw new Failure("目标目录已变化");
                        if (conversion != null)
                        {
                            var journalIndex = i;
                            var backup = ConvertLink(e, parentKey, conversion, gate, (path, intent) =>
                            {
                                job.Entries[journalIndex].LinkBackup = path;
                                job.Entries[journalIndex].Conversion = intent;
                                // 转换日志必须先落盘才允许移动原文件；保存失败则中止转换。
                                if (!persist(Clone(job))) throw new Failure("历史记录保存失败，已停止转换，文件未改动");
                            });
                            job.Entries[i].LinkBackup = backup;
                            job.Entries[i].Result = "已创建";
                        }
                        else
                        {
                            job.Entries[i].Result = Apply(job.Entries[i], parentKey);
                        }

                        var result = job.Entries[i].Result;
                        if (result == "已创建") sample.Made++;
                        if (result == "已建目录") sample.Directories++;
                        if (result == "已关联") sample.Skipped++;
                        if (e.Dir) parents[e.Dst] = job.Entries[i].TargetDirectoryKey!;
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        job.Entries[i].Result = ex.Message;
                        sample.Failed++;
                        errors++;
                        if (job.Entries[i].Conversion != null && job.Entries[i].LinkBackup != null)
                        {
                            var conv = job.Entries[i].Conversion!;
                            var backupFact = Fs.FactOf(job.Entries[i].LinkBackup!);
                            if (backupFact == null || backupFact.Key != conv.Original)
                            {
                                job.Entries[i].LinkBackup = null;
                                job.Entries[i].Conversion = null;
                            }
                        }
                    }
                }
                else { errors++; sample.Skipped++; }

                sample.Done = i + 1;
                var now = watch.ElapsedMilliseconds;
                if (now - lastReport >= 90 || sample.Done == job.Entries.Count)
                {
                    lastReport = now;
                    update(new LinkProgress
                    {
                        Current = sample.Current, Made = sample.Made, Failed = sample.Failed,
                        Skipped = sample.Skipped, Directories = sample.Directories, Done = sample.Done
                    });
                }
                // 大任务节流：周期性落盘最多每 3 秒一次，避免每 512 项全量序列化历史库。
                if ((i + 1) % 512 == 0 && now - lastSave >= 3000)
                {
                    lastSave = now;
                    persist(Clone(job));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 取消：保留已完成进度并随返回值持久化，不用初始预检覆盖历史。
        }
        finally
        {
            update(new LinkProgress
            {
                Current = sample.Current, Made = sample.Made, Failed = sample.Failed,
                Skipped = sample.Skipped, Directories = sample.Directories, Done = sample.Done
            });
        }

        job.Status = gate.Token.IsCancellationRequested ? "已取消" : errors > 0 ? "部分完成" : "成功";
        persist(job);
        return job;
    }

    private static string Apply(Entry e, Key parent)
    {
        // 写入前重新确认实际父目录身份，防止父目录被替换后链接落到错误位置。
        var parentFact = Fs.FactOf(Fs.Parent(e.Dst));
        if (parentFact == null || !parentFact.Dir || parentFact.Special || parentFact.Key != parent)
            throw new Failure("目标目录已变化");

        if (e.Dir)
        {
            var merging = e.Result == "合并";
            if (!merging)
            {
                if (Fs.Exists(e.Dst)) throw new Failure("目标已变化");
                try { Directory.CreateDirectory(e.Dst); }
                catch (Exception ex) { throw new Failure(ex.Message); }
            }
            var info = Fs.FactOf(e.Dst) ?? throw new Failure("目标目录已变化");
            if (!info.Dir || info.Special) throw new Failure("目标目录已变化");
            if (merging && e.TargetDirectoryKey != null && info.Key != e.TargetDirectoryKey) throw new Failure("目标目录已变化");
            e.TargetDirectoryKey = info.Key;
            return merging ? "合并" : "已建目录";
        }

        var from = Fs.FactOf(e.Src) ?? throw new Failure("来源已变化");
        if (!from.File || from.Key != e.Key) throw new Failure("来源已变化");

        if (e.Result == "已关联")
        {
            var target = Fs.FactOf(e.Dst) ?? throw new Failure("目标已变化");
            if (!from.ConfirmedLink(target)) throw new Failure("目标已变化");
            return "已关联";
        }

        if (Fs.Exists(e.Dst)) throw new Failure("目标已存在，未覆盖");

        if (!Fs.CreateHardLink(e.Dst, e.Src, out var code))
        {
            if (code == 183) throw new Failure("目标已存在，未覆盖");
            throw new Failure(Fs.ErrorText(code));
        }
        var src = Fs.FactOf(e.Src);
        var dst = Fs.FactOf(e.Dst);
        if (src == null || dst == null || src.Key != e.Key || !src.ConfirmedLink(dst))
            throw new Failure("已写入，身份或链接数异常，请核验");
        return "已创建";
    }

    // ───────────────────────────── 冲突转换 ─────────────────────────────

    public LinkComparison CompareLink(Entry entry, Key root)
    {
        if (entry.Result != "同名冲突") throw new Failure("不可转换");
        var src = Fs.FactOf(entry.Src);
        if (src == null || !src.File || src.Key != entry.Key || src.Key.Dev != root.Dev) throw new Failure("来源已变化");
        var dst = Fs.FactOf(entry.Dst);
        if (dst == null || !dst.File) throw new Failure("目标已变化");

        var sourceHash = Fs.Sha256(entry.Src);
        var targetHash = src.Size == dst.Size ? Fs.Sha256(entry.Dst) : null;
        var equal = targetHash != null && targetHash == sourceHash;
        return new LinkComparison
        {
            SourceKey = src.Key, SourceSize = src.Size, SourceMtimeTicks = src.MtimeTicks,
            TargetKey = dst.Key, TargetSize = dst.Size, TargetMtimeTicks = dst.MtimeTicks, TargetLinks = dst.Count,
            SourceHash = sourceHash, TargetHash = targetHash,
            Classification = equal ? "内容相同" : "内容不同"
        };
    }

    private string ConvertLink(Entry entry, Key parent, LinkComparison cmp, Gate gate, Action<string, ConversionIntent> prepare)
    {
        if (!cmp.Equal || cmp.TargetHash == null || cmp.SourceKey != entry.Key || entry.Result != "同名冲突")
            throw new Failure("请重新核验");
        if (cmp.SourceKey == cmp.TargetKey) throw new Failure("请重新核验");
        var dir = Fs.Parent(entry.Dst);
        var dirFact = Fs.FactOf(dir);
        if (dirFact == null || dirFact.Key != parent) throw new Failure("目标目录已变化");

        void ValidateSource()
        {
            var s = Fs.FactOf(entry.Src);
            if (s == null || !s.File || s.Key != cmp.SourceKey || s.Size != cmp.SourceSize || s.MtimeTicks != cmp.SourceMtimeTicks)
                throw new Failure("来源已变化");
        }
        ValidateSource();
        if (Fs.Sha256(entry.Src, gate.Token) != cmp.SourceHash) throw new Failure("来源已变化");

        var temp = Path.Combine(dir, ".duolinnk-link-" + Guid.NewGuid().ToString("N"));
        if (!Fs.CreateHardLink(temp, entry.Src, out var code)) throw new Failure(Fs.ErrorText(code));
        var sourceKey = cmp.SourceKey;
        var tempMine = true;
        void CleanupTemp()
        {
            if (!tempMine) return;
            var t = Fs.FactOf(temp);
            if (t != null && t.Key == sourceKey) Fs.TryDelete(temp);
        }

        try
        {
            gate.Checkpoint();
            // 目标必须是预检时的那一个文件
            var target = Fs.FactOf(entry.Dst);
            if (target == null || !target.File || target.Key != cmp.TargetKey || target.Size != cmp.TargetSize ||
                target.MtimeTicks != cmp.TargetMtimeTicks || target.Count != cmp.TargetLinks)
                throw new Failure("目标已变化");
            if (Fs.Sha256(entry.Dst, gate.Token) != cmp.TargetHash) throw new Failure("目标已变化");
            ValidateSource();
            var tempFact = Fs.FactOf(temp);
            if (tempFact == null || tempFact.Key != sourceKey) throw new Failure("来源已变化");

            var backupName = "DuoLinnk-" + Guid.NewGuid().ToString("N").ToUpperInvariant() + ".backup";
            var backupPath = Path.Combine(dir, backupName);
            var intent = new ConversionIntent
            {
                Parent = parent, Original = cmp.TargetKey, OriginalSize = cmp.TargetSize,
                OriginalMtimeTicks = cmp.TargetMtimeTicks, Digest = cmp.TargetHash, Stage = Path.GetFileName(temp)
            };
            prepare(backupPath, intent);
            gate.Checkpoint();

            if (!Fs.MoveNoClobber(entry.Dst, backupPath, out var code1))
                throw new Failure("无法安全备份，已停止替换 · " + Fs.ErrorText(code1));
            var moved = Fs.FactOf(backupPath);
            if (moved == null || moved.Key != cmp.TargetKey)
            {
                if (!Fs.Exists(entry.Dst)) Fs.MoveNoClobber(backupPath, entry.Dst, out _);
                throw new Failure("目标已变化");
            }
            if (!Fs.MoveNoClobber(temp, entry.Dst, out var code2))
            {
                tempMine = false;
                if (Fs.MoveNoClobber(backupPath, entry.Dst, out _)) throw new Failure("替换中断，已还原");
                throw new Failure("替换中断，原文件保留于 · " + backupPath);
            }
            tempMine = false;

            var a = Fs.FactOf(entry.Src);
            var b = Fs.FactOf(entry.Dst);
            if (a == null || b == null || a.Key != sourceKey || !a.ConfirmedLink(b))
                throw new Failure("已写入，身份或链接数异常，请核验");
            return backupPath;
        }
        catch
        {
            CleanupTemp();
            throw;
        }
    }

    // ───────────────────────────── 核验 ─────────────────────────────

    public Job Verify(Job original, CancellationToken token = default)
    {
        var j = Clone(original);
        var current = Fs.VolumeId(j.Dest);
        var offline = j.VolumeId != null && current != j.VolumeId;
        var destination = Fs.FactOf(j.Dest);
        var rootChanged = destination == null || destination.Key != j.DestKey || current != j.VolumeId;

        if (offline)
        {
            foreach (var e in j.Entries) e.Check = "设备离线";
            j.Changes = new List<Entry>();
            j.Verified = DateTime.Now;
            return j;
        }

        var changedSources = new List<string>();
        var dirKeys = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in j.Entries.Where(e => e.Dir && e.Key != null))
        {
            var src = e.Src;
            if (!dirKeys.ContainsKey(src)) dirKeys[src] = e.Key!;
        }
        foreach (var source in j.Sources)
        {
            if (dirKeys.TryGetValue(source.Url, out var old))
            {
                var now = Fs.FactOf(source.Url);
                if (now != null && now.Key != old) changedSources.Add(source.Url);
            }
        }

        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < j.Entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var e = j.Entries[i];
            var parent = Fs.Parent(e.Dst);
            if (blocked.Contains(parent))
            {
                e.Check = "上级目录冲突";
                if (e.Dir) blocked.Add(e.Dst);
                continue;
            }
            if (e.Dir)
            {
                e.Check = "";
                var target = Fs.FactOf(e.Dst);
                if (target != null)
                {
                    if (!target.Dir) e.Check = "类型冲突";
                    else if (target.Key.Dev != j.DestKey.Dev || (e.TargetDirectoryKey != null && e.TargetDirectoryKey != target.Key))
                        e.Check = "目标目录已变化";
                    if (e.Check.Length > 0) blocked.Add(e.Dst);
                }
                continue;
            }
            if (i % 256 == 0) Progress?.Invoke($"核验 {i + 1} / {j.Entries.Count}");

            var a = Fs.FactOf(e.Src);
            var b = Fs.FactOf(e.Dst);
            string state;
            if (current != null && current != j.VolumeId) state = "卷已改变";
            else if (a == null && b == null) state = "双方缺失";
            else if (a == null) state = "来源缺失";
            else if (b == null)
            {
                if (rootChanged) state = "目标目录不可用";
                else if (changedSources.Any(s => Fs.Inside(e.Src, s)) || !a.File || a.Key != e.Key) state = "来源已变化";
                else state = "目标缺失";
            }
            else if (a.Dir != b.Dir) state = "类型冲突";
            else if (!a.File || a.Key != b.Key) state = "身份不同";
            else if (!a.ConfirmedLink(b)) state = "文件身份或链接数异常";
            else state = a.Key.Inode == e.Key?.Inode ? "仍关联" : "关联但已变化";
            e.Check = state;
            if (state == "类型冲突" && b != null && b.Dir) blocked.Add(e.Dst);
        }

        j.Changes = rootChanged ? new List<Entry>() : InspectChanges(j, blocked, token);
        if (rootChanged)
        {
            foreach (var e in j.Entries.Where(e => e.Dir)) e.Check = "目标目录不可用";
        }
        j.Verified = DateTime.Now;
        return j;
    }

    private List<Entry> InspectChanges(Job job, HashSet<string> blocked, CancellationToken token)
    {
        var delta = new List<Entry>();
        var recorded = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in job.Entries)
        {
            if (!recorded.TryGetValue(e.Src, out var prior) || (prior.Dir && prior.Key == null && e.Dir)) recorded[e.Src] = e;
        }
        var tracked = new HashSet<string>(job.Entries.Select(e => e.Dst), StringComparer.OrdinalIgnoreCase);

        foreach (var source in job.Sources)
        {
            token.ThrowIfCancellationRequested();
            var root = source.Url;
            if (!recorded.TryGetValue(root, out var prior) || !prior.Dir || prior.Key == null) continue;
            var top = prior.Dst;
            if (blocked.Contains(top)) continue;
            if (prior.Result is not ("已建目录" or "合并")) continue;

            var current = Fs.FactOf(root);
            if (current == null) { delta.Add(DirIssue(root, top, "来源目录缺失")); continue; }
            if (!current.Dir || current.Key != prior.Key || current.Key.Dev != job.DestKey.Dev)
            {
                delta.Add(DirIssue(root, top, "来源目录已变化")); continue;
            }

            var excluded = new HashSet<string>(blocked, StringComparer.OrdinalIgnoreCase);
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string Destination(string path) => path.Length <= root.Length ? top : Path.Combine(top, path[(root.Length + 1)..]);

            Walk(root, deep: true, skipHidden: job.SkipHidden == true, descend: dir =>
            {
                var dst = Destination(dir);
                if (excluded.Contains(dst)) return false;
                if (dir == root) return true;
                var d = Fs.FactOf(dst);
                if (d == null || !d.Dir || d.Special || d.Key.Dev != job.DestKey.Dev)
                {
                    excluded.Add(dst);
                    delta.Add(new Entry
                    {
                        Src = dir, Dst = dst, Dir = true, Result = "目录检查",
                        Check = d == null ? "目录待创建" : !d.Dir ? "类型冲突" : "目标目录已变化"
                    });
                    return false;
                }
                return true;
            }, visit: (_, _, _) => { }, token: token);

            Walk(root, deep: true, skipHidden: job.SkipHidden == true, descend: dir => !excluded.Contains(Destination(dir)), visit: (path, f, reason) =>
            {
                var dst = Destination(path);
                if (reason.Length > 0)
                {
                    excluded.Add(dst);
                    delta.Add(new Entry { Src = path, Dst = dst, Key = f?.Key, Dir = f?.Dir ?? false, Result = "跳过", Check = reason });
                    return;
                }
                if (f == null || !f.File || recorded.ContainsKey(path)) return;
                present.Add(dst);
                string state;
                var other = Fs.FactOf(dst);
                if (other != null)
                {
                    if (!other.File) { state = "类型冲突"; excluded.Add(dst); }
                    else state = f.ConfirmedLink(other) ? "新增已关联" : "新增同名冲突";
                }
                else state = "新增文件";
                delta.Add(new Entry { Src = path, Dst = dst, Key = f.Key, Result = "增量", Check = state });
            }, token: token);

            token.ThrowIfCancellationRequested();
            var topFact = Fs.FactOf(top);
            if (excluded.Contains(top) || topFact == null || !topFact.Dir || topFact.Special || topFact.Key.Dev != job.DestKey.Dev) continue;

            // 目标多余文件：映射回来源路径，来源不存在才算额外
            Walk(top, deep: true, skipHidden: job.SkipHidden == true, descend: dir => !excluded.Contains(dir), visit: (dst, f, reason) =>
            {
                if (excluded.Contains(dst) || present.Contains(dst)) return;
                if (reason.Length > 0 || f == null || !f.File || tracked.Contains(dst)) return;
                var src = dst.Length <= top.Length ? root : Path.Combine(root, dst[(top.Length + 1)..]);
                if (Fs.Exists(src)) return;
                delta.Add(new Entry { Src = src, Dst = dst, Key = f.Key, Result = "目标检查", Check = "目标额外文件" });
            }, token: token);
        }
        return delta;
    }

    private static Entry DirIssue(string src, string dst, string reason) =>
        new() { Src = src, Dst = dst, Dir = true, Result = "目录检查", Check = reason };

    // ───────────────────────────── 补链 ─────────────────────────────

    public RepairResult Repair(Job original, List<Entry> approved, Gate gate, bool record = true)
    {
        if (approved.Count == 0) throw new Failure("没有选择文件");
        var fresh = Verify(original, gate.Token);
        var safe = fresh.Candidates.Where(c => !c.Dir).GroupBy(c => c.Dst, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var sources = new List<SourceRef>();
        foreach (var item in approved)
        {
            if (!Job.Candidate(item) || !safe.TryGetValue(item.Dst, out var matches) || matches.Count != 1)
                throw new Failure("状态已变化，未开始补链。请重新核验 · " + item.Dst);
            var match = matches[0];
            if (match.Src != item.Src || match.Key != item.Key || match.Check != item.Check)
                throw new Failure("状态已变化，未开始补链。请重新核验 · " + item.Dst);
            if (!Fs.Inside(item.Dst, original.Dest) || Fs.Leaf(item.Dst) != Fs.Leaf(item.Src))
                throw new Failure("状态已变化，未开始补链。请重新核验 · " + item.Dst);
            var relative = Fs.Parent(item.Dst).Length > original.Dest.Length
                ? Fs.Parent(item.Dst)[(original.Dest.Length + 1)..] : "";
            sources.Add(new SourceRef { Url = item.Src, Prefix = relative });
        }

        var p = Plan(sources, original.Dest, original.SkipHidden == true, false);
        var files = p.Files;
        if (p.DestKey != original.DestKey || p.VolumeId != original.VolumeId || files.Count != approved.Count ||
            !files.Zip(approved).All(pair => pair.First.Dst == pair.Second.Dst && pair.First.Key == pair.Second.Key && pair.First.Result == "待创建"))
            throw new Failure("预览已过期，请重新核验");

        gate.Checkpoint();
        var merged = fresh;
        if (record) Store.SaveJob(merged);
        var result = Execute(p, gate, null, null, null, record: false);

        var count = 0;
        var failures = new List<string>();
        var baseline = new HashSet<string>(merged.Entries.Select(e => e.Dst), StringComparer.OrdinalIgnoreCase);
        var rebuilt = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Entries.Where(e => e.Dir && e.Result == "已建目录" && e.TargetDirectoryKey != null))
            rebuilt[item.Dst] = item.TargetDirectoryKey!;
        foreach (var e in merged.Entries.Where(e => e.Dir))
            if (rebuilt.TryGetValue(e.Dst, out var key)) e.TargetDirectoryKey = key;

        foreach (var item in result.Files)
        {
            if (item.Result != "已创建") { failures.Add(item.Dst + " · " + item.Result); continue; }
            count++;
            if (baseline.Add(item.Dst))
            {
                var row = item;
                row.Result = "增量补建";
                merged.Entries.Add(row);
            }
        }
        merged.Changes = null;
        merged.Verified = null;
        foreach (var e in merged.Entries) e.Check = "";
        merged.LastRepair = DateTime.Now;
        merged.RepairCount = count;
        if (record) Store.SaveJob(merged);
        if (!gate.Token.IsCancellationRequested)
        {
            try
            {
                merged = Verify(merged);
                if (record) Store.SaveJob(merged);
            }
            catch (OperationCanceledException) { }
        }
        return new RepairResult { Job = merged, Count = count, Failed = failures };
    }

    // ───────────────────────────── 继续创建 ─────────────────────────────

    public Job ContinuePlan(Job old, CancellationToken token = default)
    {
        if (!old.Resumable) throw new Failure("该任务无需继续创建");
        var destFact = Fs.FactOf(old.Dest);
        if (destFact == null || destFact.Key != old.DestKey || Fs.VolumeId(old.Dest) != old.VolumeId)
            throw new Failure("目标卷已变化");
        foreach (var row in old.PendingConversions)
        {
            var state = ConversionState(row, old);
            if (state != "转换完成，备份已保留" && state != "原件仍在目标位置" && state != "原件已恢复")
                throw new Failure("请先处理未完成的转换");
        }
        var fresh = Plan(old.Sources, old.Dest, old.SkipHidden == true, false);
        if (fresh.DestKey != old.DestKey || fresh.VolumeId != old.VolumeId) throw new Failure("目标卷已变化");
        var prior = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in old.Entries) prior[row.Dst] = row;
        foreach (var row in fresh.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!prior.TryGetValue(row.Dst, out var before)) throw new Failure("来源清单已变化，请新建任务");
            if (before.Src != row.Src || before.Key != row.Key || before.Dir != row.Dir) throw new Failure("来源清单已变化，请新建任务");
            if (before.TargetDirectoryKey != null && row.TargetDirectoryKey != before.TargetDirectoryKey) throw new Failure("目标目录已变化");
            if (before.LinkBackup != null && before.Conversion?.RestoredAt == null && row.Result == "待创建") throw new Failure("请先处理未完成的转换");
        }
        if (fresh.Entries.Count != prior.Count) throw new Failure("来源清单已变化，请新建任务");
        return fresh;
    }

    // ───────────────────────────── 转换恢复 ─────────────────────────────

    public string ConversionState(Entry e, Job job)
    {
        if (e.Conversion == null || e.LinkBackup == null) return "请手动核对目标与备份";
        var intent = e.Conversion;
        var parent = Fs.Parent(e.Dst);
        var destFact = Fs.FactOf(job.Dest);
        if (destFact == null || destFact.Key != job.DestKey || Fs.VolumeId(job.Dest) != job.VolumeId) return "请手动核对目标与备份";
        var parentFact = Fs.FactOf(parent);
        if (parentFact == null || parentFact.Key != intent.Parent) return "请手动核对目标与备份";
        if (intent.RestoredAt != null) return "原件已恢复";
        if (Fs.Parent(e.LinkBackup) != parent) return "请手动核对目标与备份";
        var backup = Fs.FactOf(e.LinkBackup);
        if (backup == null)
        {
            var target = Fs.FactOf(e.Dst);
            return target != null && target.Key == intent.Original ? "原件仍在目标位置" : "请手动核对目标与备份";
        }
        if (!backup.File || backup.Key != intent.Original || backup.Size != intent.OriginalSize || backup.MtimeTicks != intent.OriginalMtimeTicks)
            return "请手动核对目标与备份";
        var now = Fs.FactOf(e.Dst);
        if (now == null) return "目标缺失，可恢复原件";
        if (now.Key == e.Key)
        {
            var src = Fs.FactOf(e.Src);
            if (src != null && src.ConfirmedLink(now)) return "转换完成，备份已保留";
        }
        return "请手动核对目标与备份";
    }

    public void RestoreOriginal(Entry entry, Job job)
    {
        if (entry.Conversion == null || entry.LinkBackup == null || ConversionState(entry, job) != "目标缺失，可恢复原件")
            throw new Failure("请手动核对目标与备份");
        var journal = entry.Conversion;
        var backupFact = Fs.FactOf(entry.LinkBackup);
        if (backupFact == null || !backupFact.File || backupFact.Key != journal.Original ||
            backupFact.Size != journal.OriginalSize || backupFact.MtimeTicks != journal.OriginalMtimeTicks)
            throw new Failure("目标已变化");
        if (Fs.Sha256(entry.LinkBackup) != journal.Digest) throw new Failure("目标已变化");
        if (!Fs.MoveNoClobber(entry.LinkBackup, entry.Dst, out var code)) throw new Failure("无法恢复原件 · " + Fs.ErrorText(code));
        var restored = Fs.FactOf(entry.Dst);
        if (restored == null || restored.Key != journal.Original) throw new Failure("请手动核对目标与备份");
    }

    /// <summary>恢复原件成功后记录状态：标记 restoredAt，并清空核验结果等待重新核验。</summary>
    public Job RecordRestore(Entry row, Job job)
    {
        var updated = Clone(job);
        var target = updated.Entries.FirstOrDefault(e => string.Equals(e.Dst, row.Dst, StringComparison.OrdinalIgnoreCase));
        if (target?.Conversion == null) return job;
        var intent = target.Conversion;
        target.Conversion = new ConversionIntent
        {
            Parent = intent.Parent, Original = intent.Original, OriginalSize = intent.OriginalSize,
            OriginalMtimeTicks = intent.OriginalMtimeTicks, Digest = intent.Digest, Stage = intent.Stage,
            RestoredAt = DateTime.Now
        };
        target.Result = "原件已恢复";
        target.Check = "";
        updated.Verified = null;
        updated.Changes = null;
        return updated;
    }

    public string? TemporaryLink(Entry row, Job job)
    {
        if (row.Conversion == null || row.Key == null) return null;
        var intent = row.Conversion;
        if (!intent.Stage.StartsWith(".duolinnk-link-", StringComparison.Ordinal)) return null;
        var parent = Fs.Parent(row.Dst);
        var stage = Path.Combine(parent, intent.Stage);
        var parentFact = Fs.FactOf(parent);
        if (parentFact == null || parentFact.Key != intent.Parent) return null;
        var fact = Fs.FactOf(stage);
        if (fact == null || fact.Key != row.Key) return null;
        var src = Fs.FactOf(row.Src);
        if (src == null || !src.ConfirmedLink(fact)) return null;
        return stage;
    }
}
