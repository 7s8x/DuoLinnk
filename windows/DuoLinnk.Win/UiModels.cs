using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using DuoLinnk.Core;

namespace DuoLinnk;

/// <summary>界面辅助：资源画刷、资源管理器定位、剪贴板。</summary>
public static class Ui
{
    public static Brush Brush(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Black;

    public static void Reveal(string path)
    {
        try
        {
            if (Directory.Exists(path) || File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                return;
            }
            var parent = Path.GetDirectoryName(path);
            if (parent != null && Directory.Exists(parent))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + parent + "\"") { UseShellExecute = true });
        }
        catch { /* 忽略定位失败 */ }
    }

    public static void Open(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static bool CopyText(string text)
    {
        for (var i = 0; i < 4; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch { System.Threading.Thread.Sleep(40); }
        }
        return false;
    }
}

public sealed class LinkTotals
{
    public int Files { get; set; }
    public int Pending { get; set; }
    public int Existing { get; set; }
    public int Conflicts { get; set; }
    public int Issues { get; set; }
    public int Dirs { get; set; }
    public long Size { get; set; }
}

public sealed class LinkPreviewRow
{
    public Entry Entry { get; init; } = null!;
    public string Name { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public Brush StatusBrush { get; init; } = Brushes.Black;
    public string Tooltip { get; init; } = "";
    public string Icon { get; init; } = "";
    public Thickness Indent { get; init; }
    public string Chevron { get; init; } = "";
    public Visibility ChevronVisibility { get; init; }
}

public sealed class QueryRow
{
    public Hit Hit { get; init; } = null!;
    public string Name { get; init; } = "";
    public string Id { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string CountText { get; init; } = "";
    public string LocatedText { get; init; } = "";
    public string StateText { get; init; } = "";
    public Brush StateBrush { get; init; } = Brushes.Black;
}

public sealed class HistoryRow
{
    public Job Job { get; init; } = null!;
    public string Name { get; init; } = "";
    public string DateText { get; init; } = "";
    public string FilesText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public string SummaryText { get; init; } = "";
    public Brush SummaryBrush { get; init; } = Brushes.Black;
}

public sealed class DetailRow
{
    public Entry Entry { get; init; } = null!;
    public string Icon { get; init; } = "";
    public string Relative { get; init; } = "";
    public string ResultText { get; init; } = "";
    public string CheckText { get; init; } = "";
    public Brush CheckBrush { get; init; } = Brushes.Black;
    public string Tooltip { get; init; } = "";
    public bool HasBackup { get; init; }
    public string? BackupPath { get; init; }
    public bool Attention { get; init; }
    public bool TargetOnly { get; init; }
}

public sealed class CopyRow
{
    public CopyItem Item { get; init; } = null!;
    public string Icon { get; init; } = "";
    public string Name { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public Brush StatusBrush { get; init; } = Brushes.Black;
    public string Tooltip { get; init; } = "";
}

public sealed class RepairRow : INotifyPropertyChanged
{
    private bool _selected;
    public Entry Entry { get; init; } = null!;
    public string Src { get; init; } = "";
    public string Dst { get; init; } = "";
    public string CheckText { get; init; } = "";
    public Brush CheckBrush { get; init; } = Brushes.Black;
    public bool MissingOnly => Entry.Check == "目标缺失";

    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class LinkConflictRow : INotifyPropertyChanged
{
    private string _compareText = "待比对";
    private Brush _compareBrush = Ui.Brush("TextSecondaryBrush");
    private bool _chosen;
    public Entry Entry { get; init; } = null!;
    public string RelPath { get; init; } = "";
    public string ConflictType { get; init; } = "";
    public string Icon { get; init; } = "";
    public LinkComparison? Comparison { get; set; }
    public bool CanConvert => Entry.Result == "同名冲突" && Comparison?.Equal == true && Comparison.SourceKey != Comparison.TargetKey;

    public string CompareText
    {
        get => _compareText;
        set { _compareText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompareText))); }
    }

    public Brush CompareBrush
    {
        get => _compareBrush;
        set { _compareBrush = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompareBrush))); }
    }

    public bool Chosen
    {
        get => _chosen;
        set
        {
            _chosen = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Chosen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActionText)));
        }
    }

    public string ActionText => _chosen ? "备份后转换" : "跳过";

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class CopyConflictRow : INotifyPropertyChanged
{
    private bool _replace;
    public CopyItem Item { get; init; } = null!;
    public string RelPath { get; init; } = "";
    public string DetailText { get; init; } = "";
    public string Icon { get; init; } = "";

    public bool Replace
    {
        get => _replace;
        set { _replace = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Replace))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
