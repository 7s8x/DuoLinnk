using System.Diagnostics;
using System.IO;
using System.Text;

namespace DuoLinnk.Core;

/// <summary>查询扫描：按文件身份（卷 + 文件索引）分组，定位同一文件的全部硬链接路径。</summary>
public sealed class Scanner
{
    private readonly Action<string> _progress;
    private readonly ScanReport _report = new();
    private readonly Dictionary<Key, int> _groups = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Key> _visited = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastUpdate;
    private int _remaining;

    public Scanner(Action<string>? progress = null) => _progress = progress ?? (_ => { });

    private static string Leaf(string path) => Fs.Leaf(path);

    private void Tick(string path)
    {
        _report.Examined++;
        if (_report.Examined % 128 != 0) return;
        var now = _clock.ElapsedMilliseconds;
        if (_report.Examined == 128 || now - _lastUpdate >= 120)
        {
            _progress($"已检查 {_report.Examined} 项 · {_groups.Count} 个文件 · {Leaf(path)}");
            _lastUpdate = now;
        }
    }

    private void Warn(string path, string message)
    {
        if (!_seen.Add(path)) return;
        _report.Hits.Add(new Hit { Id = path, Name = Leaf(path), Count = 0, Size = 0, Warning = message });
    }

    private void Add(string path, Fact fact, bool extra)
    {
        if (fact.Key.Inode == 0 || fact.Count <= 0) { Warn(path, "文件身份或链接数异常"); return; }
        var known = _groups.TryGetValue(fact.Key, out var index);
        if (extra && !known) return;
        if (!_seen.Add(path)) return;
        if (known)
        {
            var hit = _report.Hits[index];
            if (hit.Count != fact.Count || hit.Paths.Count >= hit.Count) hit.Warning = "链接数变化，请刷新";
            if (hit.Paths.Count < hit.Count) _remaining--;
            hit.Paths.Add(path);
        }
        else
        {
            _groups[fact.Key] = _report.Hits.Count;
            _report.Hits.Add(new Hit { Id = path, Name = Leaf(path), Count = fact.Count, Size = fact.Size, Paths = new List<string> { path } });
            _remaining += Math.Max(0, fact.Count - 1);
        }
    }

    private void Traverse(string root, bool deep, bool extra, CancellationToken token)
    {
        var info = Fs.FactOf(root);
        if (info == null) { Warn(root, "无法访问"); return; }
        if (info.Special) { Warn(root, "已跳过特殊项目"); return; }
        if (info.File) { Tick(root); Add(root, info, extra); return; }
        if (!info.Dir) { Warn(root, "已跳过特殊项目"); return; }

        var pending = new Stack<(string Path, Key Key)>();
        pending.Push((root, info.Key));
        while (!token.IsCancellationRequested && (!extra || _remaining > 0) && pending.Count > 0)
        {
            var (folder, key) = pending.Pop();
            if (_visited.Contains(key)) continue;
            string[] children;
            try { children = Directory.GetFileSystemEntries(folder); }
            catch { Warn(folder, "无法读取目录"); continue; }
            _visited.Add(key);
            _report.Folders++;
            foreach (var child in children)
            {
                if (token.IsCancellationRequested || (extra && _remaining <= 0)) break;
                Tick(folder);
                var f = Fs.FactOf(child);
                if (f == null) { Warn(child, "无法访问"); continue; }
                if (f.Special) { Warn(child, "已跳过特殊项目"); continue; }
                if (f.Dir) { if (deep) pending.Push((child, f.Key)); }
                else if (f.File) Add(child, f, extra);
                else Warn(child, "已跳过特殊项目");
            }
        }
    }

    public ScanReport Report(List<string> inputs, bool deep, List<string> scopes, List<string>? known = null,
        List<Job>? history = null, CancellationToken token = default)
    {
        foreach (var input in inputs)
        {
            if (token.IsCancellationRequested) break;
            Traverse(input, deep, extra: false, token);
        }

        void Check(string path)
        {
            if (token.IsCancellationRequested || _seen.Contains(path)) return;
            if (Fs.FactOf(path) is { File: true } f) { Tick(path); Add(path, f, extra: true); }
        }

        foreach (var path in known ?? new List<string>())
        {
            if (token.IsCancellationRequested || _remaining <= 0) break;
            Check(path);
        }
        if (history != null)
        {
            foreach (var job in history)
            {
                foreach (var item in job.Entries)
                {
                    if (token.IsCancellationRequested || _remaining <= 0) { break; }
                    if (!item.Linked) continue;
                    Check(item.Src);
                    if (_remaining > 0) Check(item.Dst);
                }
                if (token.IsCancellationRequested || _remaining <= 0) break;
            }
        }

        if (!deep) _visited.Clear();
        if (scopes.Count > 0)
        {
            foreach (var scope in scopes)
            {
                if (token.IsCancellationRequested || _remaining <= 0) break;
                Traverse(scope, deep: true, extra: true, token);
            }
        }

        if (!token.IsCancellationRequested)
        {
            _report.Hits.Sort((a, b) =>
            {
                if ((a.Count == 0) != (b.Count == 0)) return a.Count == 0 ? 1 : -1;
                return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });
        }
        _report.Stats = new ScanStats();
        foreach (var hit in _report.Hits) _report.Stats.Add(hit);
        _report.Seconds = _clock.Elapsed.TotalSeconds;
        return _report;
    }

    public static string Csv(List<Hit> hits, string scope, DateTime time)
    {
        static string Cell(string value)
        {
            var danger = value.Trim().Length > 0 && "=+-@".Contains(value.Trim()[0]);
            return "\"" + (danger ? "'" : "") + value.Replace("\"", "\"\"") + "\"";
        }
        var lines = new List<string> { "\uFEFF" + "组号,文件名,已确认路径,链接总数,已定位数,状态,范围,扫描时间" };
        var stamp = time.ToString("yyyy-MM-ddTHH:mm:sszzz");
        for (var i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            foreach (var path in h.Paths)
            {
                var fields = new[]
                {
                    (i + 1).ToString(), Fs.Leaf(path), path, h.Count.ToString(),
                    (h.Count == 0 ? 0 : h.Paths.Count).ToString(), h.State, scope, stamp
                };
                lines.Add(string.Join(",", fields.Select(Cell)));
            }
        }
        return string.Join("\r\n", lines);
    }
}
