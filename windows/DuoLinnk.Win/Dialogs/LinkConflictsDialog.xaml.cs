using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public partial class LinkConflictsDialog : Window
{
    private readonly MainWindow _host;
    private readonly Job _job;
    private readonly Action<Dictionary<string, LinkComparison>> _apply;
    private List<LinkConflictRow> _rows = new();
    private LinkConflictRow? _current;

    public LinkConflictsDialog(MainWindow host, Job job, Dictionary<string, LinkComparison> current, Action<Dictionary<string, LinkComparison>> apply)
    {
        InitializeComponent();
        _host = host;
        _job = job;
        _apply = apply;

        var prefix = job.Dest.Length + 1;
        _rows = job.Entries.Where(e => e.Conflict).Select(e =>
        {
            current.TryGetValue(e.Dst, out var cmp);
            return new LinkConflictRow
            {
                Entry = e,
                RelPath = e.Dst.Length > prefix ? e.Dst[prefix..] : e.Dst,
                ConflictType = e.Result,
                Icon = e.Dir ? "\uE8B7" : "\uE7C3",
                Comparison = cmp,
                Chosen = cmp != null
            };
        }).ToList();
        foreach (var row in _rows)
        {
            if (row.Comparison != null)
            {
                row.CompareText = row.Comparison.Equal ? "内容相同" : "内容不同";
                row.CompareBrush = Ui.Brush(row.Comparison.Equal ? "GoodBrush" : "AttentionBrush");
            }
            else if (row.Entry.Result != "同名冲突")
            {
                row.CompareText = "不可转换";
                row.CompareBrush = Ui.Brush("AttentionBrush");
            }
        }
        ConflictList.ItemsSource = _rows;
        UpdateSummary();
        Loaded += (_, _) =>
        {
            if (_rows.Count > 0) ConflictList.SelectedIndex = 0;
        };
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ConflictList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _current = ConflictList.SelectedItem as LinkConflictRow;
        if (_current == null) { DetailPanel.Visibility = Visibility.Collapsed; return; }
        DetailPanel.Visibility = Visibility.Visible;
        UpdateDetail();
        if (_current.Entry.Result == "同名冲突" && _current.Comparison == null)
        {
            var row = _current;
            row.CompareText = "正在比对…";
            row.CompareBrush = Ui.Brush("TextSecondaryBrush");
            Task.Run(() =>
            {
                try { return (cmp: new LinkEngine().CompareLink(row.Entry, _job.DestKey), error: ""); }
                catch (Exception ex) { return (cmp: (LinkComparison?)null, error: ex.Message); }
            }).ContinueWith(t => Dispatcher.Invoke(() =>
            {
                if (t.Result.cmp != null)
                {
                    row.Comparison = t.Result.cmp;
                    row.CompareText = row.Comparison.Equal ? "内容相同" : "内容不同";
                    row.CompareBrush = Ui.Brush(row.Comparison.Equal ? "GoodBrush" : "AttentionBrush");
                    if (!row.CanConvert) row.Chosen = false;
                }
                else
                {
                    row.CompareText = "无法访问";
                    row.CompareBrush = Ui.Brush("AttentionBrush");
                }
                UpdateSummary();
                if (ReferenceEquals(_current, row)) UpdateDetail();
            }));
        }
    }

    private void UpdateDetail()
    {
        if (_current == null) return;
        var e = _current.Entry;
        SourceName.Text = Fs.Leaf(e.Src);
        SourceDir.Text = Fs.Parent(e.Src);
        SourceDir.ToolTip = e.Src;
        TargetName.Text = Fs.Leaf(e.Dst);
        TargetDir.Text = Fs.Parent(e.Dst);
        TargetDir.ToolTip = e.Dst;
        var cmp = _current.Comparison;
        SourceMeta.Text = cmp != null ? $"{Fmt.Bytes(cmp.SourceSize)} · {Fmt.Time(new DateTime(cmp.SourceMtimeTicks))}" : "—";
        TargetMeta.Text = cmp != null ? $"{Fmt.Bytes(cmp.TargetSize)} · {Fmt.Time(new DateTime(cmp.TargetMtimeTicks))} · 链接数 {cmp.TargetLinks}" : "";

        ChkConvert.IsEnabled = _current.CanConvert;
        ChkConvert.IsChecked = _current.Chosen;
        if (cmp == null)
        {
            CompareState.Text = e.Result == "同名冲突" ? "正在比对…" : "不可转换";
            CompareState.Foreground = Ui.Brush("TextSecondaryBrush");
        }
        else if (cmp.Equal)
        {
            CompareState.Text = "SHA-256 一致，尚未关联";
            CompareState.Foreground = Ui.Brush("GoodBrush");
        }
        else
        {
            CompareState.Text = "内容不同，不可转换";
            CompareState.Foreground = Ui.Brush("AttentionBrush");
        }
        BtnRevealSource.IsEnabled = true;
        BtnRevealTarget.IsEnabled = true;
    }

    private void ChkConvert_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        if (ChkConvert.IsChecked == true && !_current.CanConvert)
        {
            ChkConvert.IsChecked = false;
            return;
        }
        _current.Chosen = ChkConvert.IsChecked == true;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var chosen = _rows.Count(r => r.Chosen && r.CanConvert);
        SummaryText.Text = $"跳过 {_rows.Count - chosen} · 转换 {chosen}";
    }

    private void BtnRevealSource_Click(object sender, RoutedEventArgs e) { if (_current != null) Ui.Reveal(_current.Entry.Src); }
    private void BtnRevealTarget_Click(object sender, RoutedEventArgs e) { if (_current != null) Ui.Reveal(_current.Entry.Dst); }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var result = new Dictionary<string, LinkComparison>();
        foreach (var row in _rows.Where(r => r.Chosen && r.CanConvert && r.Comparison != null))
            result[row.Entry.Dst] = row.Comparison!;
        _apply(result);
        Close();
    }
}
