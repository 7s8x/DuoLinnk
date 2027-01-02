using System.Text.Json.Serialization;

namespace DuoLinnk.Core;

public sealed class SourceRef
{
    public string Url { get; set; } = "";
    public string Prefix { get; set; } = "";
    public override string ToString() => Url;
}

public sealed class ConversionIntent
{
    public Key Parent { get; set; } = new();
    public Key Original { get; set; } = new();
    public long OriginalSize { get; set; }
    public long OriginalMtimeTicks { get; set; }
    public string Digest { get; set; } = "";
    public string Stage { get; set; } = "";
    public DateTime? RestoredAt { get; set; }
}

public sealed class Entry
{
    public string Src { get; set; } = "";
    public string Dst { get; set; } = "";
    public Key? Key { get; set; }
    public bool Dir { get; set; }
    public string Result { get; set; } = "";
    public string Check { get; set; } = "";
    public Key? TargetDirectoryKey { get; set; }
    public long? LogicalBytes { get; set; }
    public string? LinkBackup { get; set; }
    public ConversionIntent? Conversion { get; set; }

    [JsonIgnore] public bool Conflict => Result is "同名冲突" or "类型冲突" or "上级目录冲突" or "占位项目冲突";
    [JsonIgnore] public bool Linked => Result is "已创建" or "已关联" or "增量补建";
    [JsonIgnore] public bool LinkedExisting => Result == "已关联";
}

public sealed class Job
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; } = DateTime.Now;
    public List<SourceRef> Sources { get; set; } = new();
    public string Dest { get; set; } = "";
    public string? VolumeId { get; set; }
    public Key DestKey { get; set; } = new();
    public List<Entry> Entries { get; set; } = new();
    public string Status { get; set; } = "预检";
    public bool? SkipHidden { get; set; }
    public DateTime? Verified { get; set; }
    public List<Entry>? Changes { get; set; }
    public DateTime? LastRepair { get; set; }
    public int? RepairCount { get; set; }

    [JsonIgnore] public string Name => string.Join("、", Sources.Select(s => Fs.Leaf(s.Url)));
    [JsonIgnore] public List<Entry> Files => Entries.Where(e => !e.Dir).ToList();
    [JsonIgnore] public List<Entry> Inspection => Entries.Concat(Changes ?? new List<Entry>()).ToList();
    [JsonIgnore] public List<Entry> Candidates => Inspection.Where(Candidate).ToList();
    [JsonIgnore] public int Additions => (Changes ?? new List<Entry>()).Count(e => e.Check == "新增文件");
    [JsonIgnore] public int Extras => (Changes ?? new List<Entry>()).Count(e => e.Check == "目标额外文件");
    [JsonIgnore] public int Problems => Inspection.Count(e => !string.IsNullOrEmpty(e.Check) && e.Check != "仍关联" && e.Check != "新增已关联");
    [JsonIgnore] public bool Resumable => Status is "中断" or "已取消";
    [JsonIgnore] public List<Entry> ConversionRecords => Entries.Where(e => e.LinkBackup != null && !e.Linked).ToList();
    [JsonIgnore] public List<Entry> PendingConversions => ConversionRecords.Where(e => e.Conversion?.RestoredAt == null).ToList();

    public static bool Candidate(Entry e) => !e.Dir && (e.Check == "新增文件" || (e.Check == "目标缺失" && e.Linked));
    public static bool IsAttention(Entry e) => !string.IsNullOrEmpty(e.Check) ? e.Check != "仍关联" && e.Check != "新增已关联" : !e.Linked && e.Result != "合并" && e.Result != "已建目录";

    [JsonIgnore]
    public string Summary
    {
        get
        {
            if (Verified == null) return "待核验";
            if (Inspection.Any(e => e.Check == "设备离线")) return "设备离线";
            if (Problems > 0) return $"{Problems} 项待处理";
            if (!Files.Any() && (Changes == null || Changes.Count == 0)) return "无文件";
            return "关联正常";
        }
    }

    public bool MatchesHistory(string query)
    {
        var term = query.Trim().ToLowerInvariant();
        if (term.Length == 0) return true;
        bool Has(string s) => s.ToLowerInvariant().Contains(term);
        if (Has(Name) || Has(Dest) || Has(Status) || Has(Summary)) return true;
        if (Sources.Any(s => Has(s.Url))) return true;
        foreach (var e in Inspection)
        {
            if (Has(e.Src) || Has(e.Dst) || Has(e.Check) || Has(e.Result)) return true;
        }
        // 日期匹配：2026、2026-12 或 2026-12-29
        var parts = term.Split(new[] { '-', '/', '.', '年', '月', '日' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is >= 1 and <= 3 && parts.All(p => int.TryParse(p, out _)))
        {
            var nums = parts.Select(int.Parse).ToArray();
            if (Date.Year == nums[0] && (nums.Length < 2 || Date.Month == nums[1]) && (nums.Length < 3 || Date.Day == nums[2])) return true;
        }
        return false;
    }
}

public sealed class LinkProgress
{
    public string Current { get; set; } = "";
    public int Made { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public int Directories { get; set; }
    public int Done { get; set; }
}

public sealed class LinkComparison
{
    public Key SourceKey { get; set; } = new();
    public long SourceSize { get; set; }
    public long SourceMtimeTicks { get; set; }
    public Key TargetKey { get; set; } = new();
    public long TargetSize { get; set; }
    public long TargetMtimeTicks { get; set; }
    public int TargetLinks { get; set; }
    public string? SourceHash { get; set; }
    public string? TargetHash { get; set; }
    public string Classification { get; set; } = "";
    public bool Equal => SourceHash != null && SourceHash == TargetHash && SourceSize == TargetSize;
}

// ───────────────────────────── 复制（robocopy） ─────────────────────────────

public sealed class CopyOptions
{
    /// <summary>true：增量复制（按大小与修改时间快筛）；false：全部文件（同名即冲突）。</summary>
    public bool Incremental { get; set; } = true;
    /// <summary>预检时读取同名文件计算 SHA-256。</summary>
    public bool Strict { get; set; }
    public bool Preserve { get; set; } = true;
    public bool SkipHidden { get; set; }
    public bool Resume { get; set; } = true;
    public bool Retry { get; set; } = true;
    public int Threads { get; set; } = 8;
    public int Retries { get; set; } = 2;
    public int WaitSeconds { get; set; } = 1;

    [JsonIgnore]
    public bool Automatic => Incremental && !Strict && Preserve && !SkipHidden && Resume && Retry && Threads == 8 && Retries == 2 && WaitSeconds == 1;

    public CopyOptions Clone() => (CopyOptions)MemberwiseClone();
}

public sealed class CopyItem
{
    public string Src { get; set; } = "";
    public string Dst { get; set; } = "";
    public bool Dir { get; set; }
    public Key? Key { get; set; }
    public long Size { get; set; }
    public long MtimeTicks { get; set; }
    public string Status { get; set; } = "";
    /// <summary>目录不参与；参与普通复制的待复制文件为 true（确认替换的项同样为 true，但执行走安全替换流程）。</summary>
    public bool Pending { get; set; }
    public bool Replace { get; set; }
    public bool Replaceable { get; set; }
    public string Classification { get; set; } = "";
    public long TargetSize { get; set; }
    public long TargetMtimeTicks { get; set; }
    public int TargetLinks { get; set; }
    public Key? TargetKey { get; set; }
    public string? SourceHash { get; set; }
    public string? TargetHash { get; set; }

    [JsonIgnore] public bool Skipped => !Dir && !Pending;
    [JsonIgnore] public bool IsConflict => Classification.Length > 0 && !Pending;
}

public sealed class CopyPlan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public List<SourceRef> Sources { get; set; } = new();
    public string Dest { get; set; } = "";
    public Key DestKey { get; set; } = new();
    public string? VolumeId { get; set; }
    public CopyOptions Options { get; set; } = new();
    public List<CopyItem> Items { get; set; } = new();
    public int Count { get; set; }
    public int Folders { get; set; }
    public int Skipped { get; set; }
    public long Size { get; set; }
    public long Writes { get; set; }
    public long? Free { get; set; }
    public string? Blocked { get; set; }
    public bool Network { get; set; }

    [JsonIgnore] public bool HasPending => Count > 0;
    [JsonIgnore] public bool Ready => Blocked == null && (Count > 0 || Folders > 0);
    [JsonIgnore] public List<CopyItem> Replacements => Items.Where(i => i.Replace).ToList();
    [JsonIgnore] public int PendingFiles => Items.Count(i => i.Pending);

    [JsonIgnore]
    public string Title
    {
        get
        {
            if (Sources.Count == 0) return "";
            var first = Fs.Leaf(Sources[0].Url);
            return first + (Sources.Count > 1 ? $" +{Sources.Count - 1}" : "") + " → " + Fs.Leaf(Dest);
        }
    }

    [JsonIgnore]
    public string Reason
    {
        get
        {
            if (Blocked != null) return Blocked;
            if (Count == 0) return Folders > 0 ? "仅创建空目录结构" : "没有可复制的项目";
            if (Network) return "网络路径 · robocopy 按预检清单逐项写入，可开启断点续传 (/Z)。";
            return Options.Incremental
                ? "robocopy 按预检清单写入目标缺少的文件，同名默认跳过。"
                : "robocopy 按预检清单写入；同名冲突需确认后备份替换。";
        }
    }

    public void SelectReplacements(ISet<string> selected)
    {
        foreach (var item in Items)
        {
            if (!item.Replaceable) continue;
            var chosen = selected.Contains(item.Dst);
            if (chosen == item.Replace) continue;
            item.Replace = chosen;
            item.Status = chosen ? "备份后替换" : item.Classification;
            item.Pending = chosen;
            Count += chosen ? 1 : -1;
            Skipped += chosen ? -1 : 1;
            Size += chosen ? item.Size : -item.Size;
            Writes += chosen ? item.Size : -item.Size;
        }
        if (Blocked == "目标空间不足") Blocked = null;
        if (Free.HasValue && Writes > Free.Value) Blocked = "目标空间不足";
        Id = Guid.NewGuid();
    }
}

public sealed class CopyRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string Dest { get; set; } = "";
    public List<string> SourcePaths { get; set; } = new();
    public string Status { get; set; } = "复制完成";
    public int Total { get; set; }
    public long Writes { get; set; }
    public int Files { get; set; }
    public int Directories { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int ExitCode { get; set; }
    public List<string> Backups { get; set; } = new();
    public List<string> BackupTargets { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public string Detail { get; set; } = "";
    public CopyOptions Options { get; set; } = new();
}

public sealed class CopyProgress
{
    public string File { get; set; } = "";
    public string Method { get; set; } = "robocopy";
    public int Finished { get; set; }
    public int Directories { get; set; }
    public int Failed { get; set; }
    public long Logical { get; set; }
    public long Transferred { get; set; }
    public int Retries { get; set; }
    public List<string> Notes { get; set; } = new();
    public List<string> Backups { get; set; } = new();
    public List<string> BackupTargets { get; set; } = new();
    public bool Checking { get; set; }
    public bool Paused { get; set; }
    public bool Cancelling { get; set; }
    public string? RecoveryStatus { get; set; }
    public void Note(string text) { if (Notes.Count < 100) Notes.Add(text); }
}

// ───────────────────────────── 查询 ─────────────────────────────

public sealed class Hit
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Paths { get; set; } = new();
    public int Count { get; set; }
    public long Size { get; set; }
    public string Warning { get; set; } = "";
    [JsonIgnore] public int Located => Count == 0 ? 0 : Paths.Count;
    [JsonIgnore]
    public string State => !string.IsNullOrEmpty(Warning) ? Warning : Paths.Count < Count ? "未完全定位" : Count == 1 ? "单链接" : "已定位";
    [JsonIgnore] public bool Problem => Warning.Length > 0 || Paths.Count < Count;
}

public sealed class ScanStats
{
    public int Single { get; set; }
    public int Multi { get; set; }
    public int Incomplete { get; set; }
    public int Warnings { get; set; }
    public int Paths { get; set; }
    public int Missing { get; set; }
    public long Bytes { get; set; }
    public int Total => Single + Multi;

    public void Add(Hit hit)
    {
        if (hit.Warning.Length > 0) Warnings++;
        if (hit.Count <= 0) return;
        if (hit.Count == 1) Single++; else Multi++;
        Paths += hit.Located;
        if (hit.Count > hit.Located) { Incomplete++; Missing += hit.Count - hit.Located; }
        Bytes += hit.Size;
    }
}

public sealed class ScanReport
{
    public List<Hit> Hits { get; set; } = new();
    public ScanStats Stats { get; set; } = new();
    public int Examined { get; set; }
    public int Folders { get; set; }
    public double Seconds { get; set; }
}
