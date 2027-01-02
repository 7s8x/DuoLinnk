using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public sealed class CopyItemRow : INotifyPropertyChanged
{
    private bool _replace;
    public CopyItem Item { get; init; } = null!;
    public string Icon { get; init; } = "";
    public string Name { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string Tooltip { get; init; } = "";
    public bool Replaceable { get; init; }
    public string StatusText => Item.Status;
    public Brush StatusBrush => Item.Pending
        ? (Item.Replace ? Ui.Brush("AttentionBrush") : Ui.Brush("AccentBrush"))
        : Item.Dir
            ? (Item.Status is "目录" or "合并" ? Ui.Brush("TextSecondaryBrush") : Ui.Brush("AttentionBrush"))
            : (Item.Status is "疑似相同" or "内容相同" or "同一文件，已跳过" ? Ui.Brush("TextSecondaryBrush") : Ui.Brush("AttentionBrush"));

    public bool Replace
    {
        get => _replace;
        set
        {
            if (_replace == value) return;
            _replace = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Replace)));
        }
    }

    public void RefreshStatus()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusBrush)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class CopyAllItemsDialog : Window
{
    private readonly CopyPlan _plan;
    private readonly Action<CopyPlan> _apply;
    private readonly List<CopyItemRow> _all;
    private List<CopyItemRow> _visible;

    public CopyAllItemsDialog(Window owner, CopyPlan plan, bool onlyIssues, Action<CopyPlan> apply)
    {
        InitializeComponent();
        Owner = owner;
        _plan = plan;
        _apply = apply;
        var prefix = plan.Dest.Length;
        _all = plan.Items.Select(item => new CopyItemRow
        {
            Item = item,
            Icon = item.Dir ? "\uE8B7" : "\uE7C3",
            Name = item.Dst.Length > prefix ? item.Dst[prefix..].TrimStart('\\') : item.Dst,
            SizeText = item.Dir ? "—" : Fmt.Bytes(item.Size),
            Tooltip = item.Src + " → " + item.Dst + " · " + item.Status +
                      (item.Classification.Length > 0 ? $" · 目标 {Fmt.Bytes(item.TargetSize)} · 链接数 {item.TargetLinks}" : ""),
            Replaceable = item.Replaceable,
            Replace = item.Replace
        }).ToList();
        _visible = _all;
        ChkOnlyIssues.IsChecked = onlyIssues;
        ItemList.ItemsSource = _visible;
        foreach (var row in _all.Where(r => r.Replaceable))
        {
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CopyItemRow.Replace)) UpdateSummary();
            };
        }
        ApplyFilter();
        UpdateSummary();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ChkOnlyIssues_Click(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var only = ChkOnlyIssues.IsChecked == true;
        _visible = only ? _all.Where(r => r.Item.Skipped || r.Item.IsConflict || r.Replaceable).ToList() : _all.ToList();
        ItemList.ItemsSource = _visible;
        CountText.Text = $"共 {_all.Count} 项" + (only ? $" · 显示 {_visible.Count} 项" : "");
    }

    private void UpdateSummary()
    {
        var chosen = _all.Count(r => r.Replaceable && r.Replace);
        SummaryText.Text = chosen > 0 ? $"将备份并替换 {chosen} 项" : "未选择替换项";
    }

    private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _all.Where(r => r.Replaceable)) row.Replace = true;
        UpdateSummary();
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _all) row.Replace = false;
        UpdateSummary();
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        var selected = new HashSet<string>(_all.Where(r => r.Replaceable && r.Replace).Select(r => r.Item.Dst), StringComparer.OrdinalIgnoreCase);
        _plan.SelectReplacements(selected);
        _apply(_plan);
        Close();
    }
}
