using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DuoLinnk.Core;

public static class Fmt
{
    public static string Bytes(long value)
    {
        if (value < 0) value = 0;
        if (value < 1000) return value + " B";
        var scale = Math.Min(4, (int)(Math.Log10(value) / 3));
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        return (value / Math.Pow(1000, scale)).ToString("0.0", CultureInfo.InvariantCulture) + " " + units[scale];
    }

    public static string Time(DateTime t) => t.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
    public static string ShortTime(DateTime t) => t.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
    public static string Clock(TimeSpan span)
    {
        if (span.TotalSeconds < 0 || double.IsNaN(span.TotalSeconds) || double.IsInfinity(span.TotalSeconds)) return "—";
        var s = (long)Math.Ceiling(span.TotalSeconds);
        return $"{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}";
    }
}

public sealed class Prefs
{
    public int Start { get; set; } = 1;
    public string Destination { get; set; } = "";
    public bool SkipHidden { get; set; }
    public bool StopOnConflict { get; set; }
    public string ScanFolder { get; set; } = "";
    public bool Recursive { get; set; } = true;
    public bool HistoryPaths { get; set; } = true;
    public List<string> Folders { get; set; } = new();
    public bool Record { get; set; } = true;
    public int Days { get; set; }
    public string Repository { get; set; } = "7s8x/DuoLinnk";

    public static string Dir
    {
        get
        {
            // 自动化测试与界面探针通过环境变量指向独立目录，避免覆盖真实用户数据。
            var custom = Environment.GetEnvironmentVariable("DUOLINNK_DATA_DIR");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DuoLinnk")
                : custom;
        }
    }
    private static string FileName => Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static JsonSerializerOptions JsonOptions => Json;

    public static Prefs Load()
    {
        try
        {
            if (File.Exists(FileName))
            {
                var prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(FileName), Json);
                if (prefs != null)
                {
                    if (!(prefs.Start is >= 0 and <= 3)) prefs.Start = 1;
                    if (prefs.Repository is "" or "7s8x/duolink") prefs.Repository = "7s8x/DuoLinnk";
                    return prefs;
                }
            }
        }
        catch { /* 损坏时回到默认设置 */ }
        return new Prefs();
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Dir);
            File.WriteAllText(FileName, JsonSerializer.Serialize(this, Json));
        }
        catch { /* 忽略写入失败 */ }
    }

    public string? DefaultDestination => string.IsNullOrWhiteSpace(Destination) ? null : Destination;

    public List<Job> Expired(IEnumerable<Job> jobs)
    {
        if (Days <= 0) return new List<Job>();
        var cutoff = DateTime.Now.AddDays(-Days);
        return jobs.Where(j => j.Date < cutoff).ToList();
    }
}

public static class Store
{
    private static readonly object Lock = new();
    private static string JobsFile => Path.Combine(Prefs.Dir, "tasks.json");
    private static string CopiesFile => Path.Combine(Prefs.Dir, "copies.json");

    /// <summary>最近一次读取历史文件失败的原因；null 表示正常。供界面提示使用。</summary>
    public static string? DataIssue { get; private set; }

    private static List<T> Read<T>(string file)
    {
        try
        {
            if (!File.Exists(file)) return new List<T>();
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file), Prefs.JsonOptions) ?? new List<T>();
        }
        catch (Exception ex)
        {
            // 读取失败：把损坏文件改名保留，绝不用空列表覆盖它。
            DataIssue = Path.GetFileName(file) + " 读取失败，已保留原文件：" + ex.Message;
            Console.Error.WriteLine("[DuoLinnk] " + DataIssue);
            try
            {
                var kept = file + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Move(file, kept);
                DataIssue += "（已改名为 " + Path.GetFileName(kept) + "）";
            }
            catch (Exception moveEx)
            {
                DataIssue += "（且无法改名：" + moveEx.Message + "，后续写入将被跳过）";
                // 改名失败说明文件被占用：进入只读保护，跳过写入以免覆盖。
                try { File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly); } catch { }
            }
            return new List<T>();
        }
    }

    private static bool Writable<T>(string file, List<T> items)
    {
        // 写入前确认现有内容可读：损坏的旧文件先改名保留，绝不用新数据直接覆盖。
        if (File.Exists(file))
        {
            try { _ = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file), Prefs.JsonOptions); }
            catch
            {
                var kept = file + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                try { File.Move(file, kept); DataIssue = Path.GetFileName(file) + " 写入前发现损坏，已改名为 " + Path.GetFileName(kept); }
                catch { return false; }
            }
        }
        return true;
    }

    private static void Write<T>(string file, List<T> items)
    {
        if (!Writable(file, items)) throw new Failure("历史记录文件损坏且无法改名，写入已跳过");
        System.IO.Directory.CreateDirectory(Prefs.Dir);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(items, Prefs.JsonOptions));
        // 保留上一份有效历史作为 .bak，再原子替换。
        if (File.Exists(file))
        {
            try { File.Copy(file, file + ".bak", overwrite: true); } catch { }
        }
        File.Move(temp, file, overwrite: true);
    }

    public static List<Job> LoadJobs()
    {
        lock (Lock) return Read<Job>(JobsFile).OrderByDescending(j => j.Date).ToList();
    }

    public static void SaveJob(Job job)
    {
        lock (Lock)
        {
            var jobs = Read<Job>(JobsFile);
            var index = jobs.FindIndex(j => j.Id == job.Id);
            if (index >= 0) jobs[index] = job; else jobs.Add(job);
            Write(JobsFile, jobs);
        }
    }

    public static void ForgetJob(Guid id)
    {
        lock (Lock)
        {
            var jobs = Read<Job>(JobsFile);
            jobs.RemoveAll(j => j.Id == id);
            Write(JobsFile, jobs);
        }
    }

    public static void ReplaceAllJobs(IEnumerable<Job> jobs)
    {
        lock (Lock) Write(JobsFile, jobs.ToList());
    }

    public static List<CopyRecord> LoadCopies()
    {
        lock (Lock) return Read<CopyRecord>(CopiesFile).OrderByDescending(r => r.Date).ToList();
    }

    public static void SaveCopy(CopyRecord record)
    {
        lock (Lock)
        {
            var items = Read<CopyRecord>(CopiesFile);
            var index = items.FindIndex(r => r.Id == record.Id);
            if (index >= 0) items[index] = record; else items.Add(record);
            Write(CopiesFile, items);
        }
    }

    public static void ForgetCopy(Guid id)
    {
        lock (Lock)
        {
            var items = Read<CopyRecord>(CopiesFile);
            items.RemoveAll(r => r.Id == id);
            Write(CopiesFile, items);
        }
    }
}

/// <summary>可暂停、可取消的协作式闸门，供长任务在每个检查点调用。</summary>
public sealed class Gate
{
    private readonly ManualResetEventSlim _resume = new(true);
    public bool Paused { get; private set; }
    public CancellationToken Token { get; set; }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused) _resume.Reset(); else _resume.Set();
    }

    public void Checkpoint()
    {
        Token.ThrowIfCancellationRequested();
        if (!Paused) return;
        while (Paused)
        {
            Token.ThrowIfCancellationRequested();
            _resume.Wait(120);
        }
        Token.ThrowIfCancellationRequested();
    }
}

public sealed class Failure : Exception
{
    public Failure(string message) : base(message) { }
}
