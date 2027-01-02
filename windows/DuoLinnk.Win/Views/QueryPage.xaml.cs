using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;
using Microsoft.Win32;

namespace DuoLinnk.Views;

public partial class QueryPage : UserControl
{
    private MainWindow _host = null!;
    private bool _compare;
    private List<string> _inputs = new();
    private bool _deep = true;
    private readonly List<string> _scopes = new();
    private ScanReport _report = new();
    private DateTime _time;
    private bool _partial;
    private int _filter;
    private string _search = "";
    private List<QueryRow> _rows = new();
    private string _scopeText = "";
    private readonly string?[] _pair = new string?[2];
    private bool _scanning;
    private bool _listUpdating;

    public QueryPage()
    {
        InitializeComponent();
    }

    public void Init(MainWindow host)
    {
        _host = host;
        _deep = host.Prefs.Recursive;
        QueryFilterSegment.SetItems("全部", "多链接", "单链接", "未完全定位", "警告");
        QueryFilterSegment.SelectionChanged += i => { _filter = i; RefreshRows(); };
        QuerySearch.Prompt = "搜索文件名或路径";
        QuerySearch.TextChangedAction += term => { _search = term; RefreshRows(); };
        UpdateEmptyState();
        UpdateCompare();
    }

    public bool Compare => _compare;

    public void SetCompare(bool compare)
    {
        _compare = compare;
        ApplyMode();
    }

    public void OnActivated() => UpdateEmptyState();

    public void ScanPaths(IEnumerable<string> paths)
    {
        _compare = false;
        ApplyMode();
        _host.SetQueryCompare(false);
        Scan(paths);
    }

    public void OnPrefsChanged()
    {
        if (_inputs.Count == 0) _deep = _host.Prefs.Recursive;
        UpdateEmptyState();
    }

    private void ApplyMode()
    {
        CompareView.Visibility = _compare ? Visibility.Visible : Visibility.Collapsed;
        SearchView.Visibility = _compare ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateEmptyState()
    {
        var empty = _inputs.Count == 0;
        EmptySearch.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ResultsView.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (!empty) return;
        var folder = _host.Prefs.ScanFolder;
        var hasDefault = folder.Length > 0 && Fs.IsDir(folder);
        BtnScanDefault.Visibility = hasDefault ? Visibility.Visible : Visibility.Collapsed;
        BtnScanDefault.ToolTip = folder;
    }

    // ───────────────────────────── 选择与拖放 ─────────────────────────────

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            if (_compare)
            {
                if (paths.Length >= 2) { _pair[0] = paths[0]; _pair[1] = paths[1]; }
                else _pair[0] = paths[0];
                UpdateCompare();
            }
            else Scan(paths);
        }
        e.Handled = true;
    }

    private void EmptySearch_Click(object sender, MouseButtonEventArgs e)
    {
        OpenChooseMenu(EmptySearch, PlacementMode.MousePoint);
    }

    private void BtnChangeInput_Click(object sender, RoutedEventArgs e)
    {
        OpenChooseMenu(BtnChangeInput, PlacementMode.Bottom);
    }

    private void OpenChooseMenu(UIElement target, PlacementMode placement)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        var files = new MenuItem { Header = "选择文件…" };
        files.Click += (_, _) => { var list = _host.PickFiles("查询文件", true); if (list.Count > 0) Scan(list); };
        var folders = new MenuItem { Header = "选择文件夹…" };
        folders.Click += (_, _) => { var list = _host.PickFolders("查询文件夹", true); if (list.Count > 0) Scan(list); };
        menu.Items.Add(files);
        menu.Items.Add(folders);
        menu.IsOpen = true;
    }

    private void BtnScanDefault_Click(object sender, RoutedEventArgs e)
    {
        var folder = _host.Prefs.ScanFolder;
        if (folder.Length > 0 && Fs.IsDir(folder)) Scan(new[] { folder });
    }

    // ───────────────────────────── 查询 ─────────────────────────────

    private void Scan(IEnumerable<string>? paths = null)
    {
        if (_host.Busy) { _host.Error("已有任务正在进行，请等待完成。"); return; }
        if (paths != null)
        {
            var list = new List<string>();
            foreach (var raw in paths)
            {
                if (!Fs.Exists(raw)) continue;
                var path = Fs.Norm(raw);
                if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
            }
            _inputs = list;
            _deep = _host.Prefs.Recursive;
            _filter = 0;
            _search = "";
            QueryFilterSegment.Select(0);
            QuerySearch.Text = "";
            _compare = false;
            ApplyMode();
            _host.SetQueryCompare(false);
        }
        UpdateEmptyState();
        if (_inputs.Count == 0) { _report = new ScanReport(); return; }

        _scanning = true;
        _report = new ScanReport();
        _partial = false;
        _time = DateTime.Now;
        UpdateResults();
        RefreshRows();

        var roots = _inputs.ToList();
        var deep = _deep;
        var extra = AllScopes();
        _scopeText = string.Join(" · ", roots.Concat(extra));
        var history = _host.Prefs.HistoryPaths ? _host.Jobs.ToList() : new List<Job>();
        _host.RunTask("正在查询…", (token, progress) => new Scanner(progress).Report(roots, deep, extra, null, history, token), (report, cancelled) =>
        {
            _scanning = false;
            _report = report ?? new ScanReport();
            _partial = cancelled;
            _time = DateTime.Now;
            UpdateResults();
            RefreshRows();
        });
    }

    private void BtnRescan_Click(object sender, RoutedEventArgs e) => Scan();

    private void ChkRecursive_Click(object sender, RoutedEventArgs e)
    {
        _deep = ChkRecursive.IsChecked == true;
        if (_inputs.Count > 0) Scan();
    }

    private List<string> AllScopes()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var raw in _scopes.Concat(_host.Prefs.Folders))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (seen.Add(raw)) list.Add(raw);
        }
        return list;
    }

    private void UpdateResults()
    {
        if (_inputs.Count > 0)
        {
            var first = _inputs[0];
            InputGlyph.Text = Fs.IsDir(first) ? "\uE8B7" : "\uE7C3";
            InputName.Text = _inputs.Count > 1 ? $"已选 {_inputs.Count} 项" : Fs.Leaf(first);
            InputPath.Text = string.Join(" · ", _inputs);
            InputPath.ToolTip = string.Join("\n", _inputs);
        }
        ChkRecursive.IsChecked = _deep;

        var stats = _report.Stats;
        StatTotal.Text = stats.Total.ToString("N0");
        StatMulti.Text = stats.Multi.ToString("N0");
        StatSingle.Text = stats.Single.ToString("N0");
        StatIncomplete.Text = stats.Incomplete.ToString("N0");
        WarningCount.Text = stats.Warnings.ToString();
        BtnWarnings.IsEnabled = stats.Warnings > 0;
        TimeText.Text = $"{_report.Seconds:0.00} s";
        PartialText.Visibility = _partial ? Visibility.Visible : Visibility.Collapsed;
        BtnScope.Content = $"扩大查询范围 ({AllScopes().Count})";
    }

    private void RefreshRows()
    {
        if (_inputs.Count == 0) return;
        IEnumerable<Hit> source = _report.Hits;
        source = _filter switch
        {
            1 => source.Where(h => h.Count > 1),
            2 => source.Where(h => h.Count == 1),
            3 => source.Where(h => h.Count > 0 && h.Located < h.Count),
            4 => source.Where(h => h.Warning.Length > 0),
            _ => source
        };
        var term = _search.Trim();
        if (term.Length > 0)
        {
            source = source.Where(h => h.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                       h.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        var attention = Ui.Brush("AttentionBrush");
        var secondary = Ui.Brush("TextSecondaryBrush");
        var good = Ui.Brush("GoodBrush");
        _rows = source.Select(h => new QueryRow
        {
            Hit = h,
            Name = h.Name,
            Id = h.Id,
            SizeText = h.Count == 0 ? "—" : Fmt.Bytes(h.Size),
            CountText = h.Count == 0 ? "—" : h.Count.ToString(),
            LocatedText = h.Count == 0 ? "—" : $"{h.Located} / {h.Count}",
            StateText = "●  " + h.State,
            StateBrush = h.Problem ? attention : h.Count == 1 ? secondary : good
        }).ToList();

        _listUpdating = true;
        QueryList.ItemsSource = _rows;
        if (_rows.Count > 0) QueryList.SelectedIndex = 0;
        _listUpdating = false;
        ListHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListHint.Text = _scanning ? "正在查询…" : "没有匹配项";
        RowCount.Text = $"{_rows.Count} 项";
        BtnExport.IsEnabled = _rows.Count > 0;
        UpdateSelection();
    }

    private List<Hit> SelectedHits() => QueryList.SelectedItems.Cast<QueryRow>().Select(r => r.Hit).ToList();

    private void QueryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_listUpdating) return;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = SelectedHits();
        PathList.Children.Clear();
        DetailPanel.Visibility = selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var single = selected.Any(h => h.Count == 1 && h.Warning.Length == 0);
        BtnCarrySingle.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        CtxCarryLink.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Count == 0) return;

        var hit = selected[0];
        DetailTitle.Text = hit.Count > 0 ? "已确认路径" : "未读取路径";
        DetailCount.Text = hit.Count == 0 ? hit.Warning : $"{hit.Located} / {hit.Count}";
        DetailMore.Text = selected.Count > 1 ? $"{selected.Count} 项" : "";
        for (var i = 0; i < hit.Paths.Count; i++)
            PathList.Children.Add(BuildPathRow(hit.Paths[i], i == 0 ? "查询路径" : "关联路径", hit.Count == 1 && hit.Warning.Length == 0));
    }

    private FrameworkElement BuildPathRow(string path, string label, bool single)
    {
        var row = new Grid { Height = 30, Background = Brushes.Transparent, Margin = new Thickness(6, 0, 6, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = "\uE8B7", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12.5,
            Foreground = (Brush)FindResource("AccentBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };
        var text = new TextBlock
        {
            Text = path, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path
        };
        var tag = new TextBlock
        {
            Text = label, FontSize = 11.5, Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0)
        };
        var reveal = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE8A7", FontSize = 12, ToolTip = "在资源管理器中显示" };
        reveal.Click += (_, _) => Ui.Reveal(path);
        var copy = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE8C8", FontSize = 12, ToolTip = "复制路径" };
        copy.Click += (_, _) => { if (!Ui.CopyText(path)) _host.Error("无法写入剪贴板。"); };

        Grid.SetColumn(icon, 0); Grid.SetColumn(text, 1); Grid.SetColumn(tag, 2); Grid.SetColumn(reveal, 3); Grid.SetColumn(copy, 4);
        row.Children.Add(icon); row.Children.Add(text); row.Children.Add(tag); row.Children.Add(reveal); row.Children.Add(copy);

        var menu = new ContextMenu();
        var carry = new MenuItem { Header = "加入复制" };
        carry.Click += (_, _) => _host.CarryToCopy(new[] { path });
        menu.Items.Add(carry);
        if (single)
        {
            var link = new MenuItem { Header = "单链接带入创建" };
            link.Click += (_, _) => _host.CarryToLink(new[] { ToSource(path) });
            menu.Items.Add(link);
        }
        row.ContextMenu = menu;
        return row;
    }

    private SourceRef ToSource(string path)
    {
        var root = _inputs.FirstOrDefault(i => !string.Equals(i, path, StringComparison.OrdinalIgnoreCase) && Fs.Inside(path, i));
        if (root == null) return new SourceRef { Url = path };
        var parent = Fs.Parent(path);
        var prefix = parent.Length > root.Length ? parent[(root.Length + 1)..] : "";
        return new SourceRef { Url = path, Prefix = prefix };
    }

    // ───────────────────────────── 操作栏 ─────────────────────────────

    private void BtnWarnings_Click(object sender, RoutedEventArgs e)
    {
        _search = "";
        QuerySearch.Text = "";
        _filter = 4;
        QueryFilterSegment.Select(4);
        RefreshRows();
    }

    private void CarrySingle()
    {
        var sources = SelectedHits().Where(h => h.Count == 1 && h.Warning.Length == 0 && h.Paths.Count > 0)
            .Select(h => ToSource(h.Paths[0])).ToList();
        if (sources.Count > 0) _host.CarryToLink(sources);
    }

    private void BtnCarrySingle_Click(object sender, RoutedEventArgs e) => CarrySingle();

    private void BtnScope_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ScopeEditorDialog(_host, _host.Prefs.Folders.ToList(), _scopes.ToList()) { Owner = _host };
        if (dialog.ShowDialog() != true) return;
        _scopes.Clear();
        _scopes.AddRange(dialog.Result);
        Scan();
    }

    private void BtnReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ScanReportDialog(_host, _report, _partial, _time, _scopeText, filter =>
        {
            _search = "";
            QuerySearch.Text = "";
            _filter = filter;
            QueryFilterSegment.Select(filter);
            RefreshRows();
        }) { Owner = _host };
        dialog.ShowDialog();
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "导出 CSV", FileName = "DuoLinnk.csv", Filter = "CSV 文件 (*.csv)|*.csv", OverwritePrompt = false };
        if (dialog.ShowDialog(_host) != true) return;
        var path = dialog.FileName;
        if (Fs.Exists(path)) { _host.Error("请选择新的文件名，避免覆盖已有文件。"); return; }
        var rows = _rows.Select(r => r.Hit).ToList();
        var scope = _scopeText + (_partial ? "（部分结果）" : "");
        var date = _time;
        _host.RunTask("正在导出…", (token, _) =>
        {
            token.ThrowIfCancellationRequested();
            File.WriteAllText(path, Scanner.Csv(rows, scope, date), new UTF8Encoding(false));
            return true;
        }, (_, _) => { });
    }

    // 右键菜单

    private void CtxReveal_Click(object sender, RoutedEventArgs e)
    {
        foreach (var hit in SelectedHits().Where(h => h.Paths.Count > 0)) Ui.Reveal(hit.Paths[0]);
    }

    private void CtxCopySelected_Click(object sender, RoutedEventArgs e)
    {
        var hits = SelectedHits();
        if (hits.Count > 0 && !Ui.CopyText(string.Join("\n", hits.Select(h => h.Id)))) _host.Error("无法写入剪贴板。");
    }

    private void CtxCopyAllPaths_Click(object sender, RoutedEventArgs e)
    {
        var paths = SelectedHits().SelectMany(h => h.Paths).ToList();
        if (paths.Count > 0 && !Ui.CopyText(string.Join("\n", paths))) _host.Error("无法写入剪贴板。");
    }

    private void CtxCarryCopy_Click(object sender, RoutedEventArgs e)
    {
        var paths = SelectedHits().Where(h => h.Warning.Length == 0 && h.Paths.Count > 0).Select(h => h.Paths[0]).ToList();
        if (paths.Count > 0) _host.CarryToCopy(paths);
    }

    private void CtxCarryLink_Click(object sender, RoutedEventArgs e) => CarrySingle();

    // ───────────────────────────── 双文件比对 ─────────────────────────────

    private void CompareA_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            if (paths.Length >= 2) { _pair[0] = paths[0]; _pair[1] = paths[1]; }
            else _pair[0] = paths[0];
            UpdateCompare();
        }
        e.Handled = true;
    }

    private void CompareB_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            if (paths.Length >= 2) { _pair[0] = paths[0]; _pair[1] = paths[1]; }
            else _pair[1] = paths[0];
            UpdateCompare();
        }
        e.Handled = true;
    }

    private void BtnChooseA_Click(object sender, RoutedEventArgs e)
    {
        var list = _host.PickFiles("选择文件 A", false);
        if (list.Count > 0) { _pair[0] = list[0]; UpdateCompare(); }
    }

    private void BtnChooseB_Click(object sender, RoutedEventArgs e)
    {
        var list = _host.PickFiles("选择文件 B", false);
        if (list.Count > 0) { _pair[1] = list[0]; UpdateCompare(); }
    }

    private void BtnClearA_Click(object sender, RoutedEventArgs e) { _pair[0] = null; UpdateCompare(); }

    private void BtnClearB_Click(object sender, RoutedEventArgs e) { _pair[1] = null; UpdateCompare(); }

    private void BtnSwap_Click(object sender, RoutedEventArgs e)
    {
        (_pair[0], _pair[1]) = (_pair[1], _pair[0]);
        UpdateCompare();
    }

    private void BtnClearPair_Click(object sender, RoutedEventArgs e)
    {
        _pair[0] = null;
        _pair[1] = null;
        UpdateCompare();
    }

    private void UpdateCompare()
    {
        var a = _pair[0];
        var b = _pair[1];
        PlaceA.Visibility = a != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyA.Visibility = a == null ? Visibility.Visible : Visibility.Collapsed;
        BtnClearA.Visibility = a != null ? Visibility.Visible : Visibility.Collapsed;
        PlaceB.Visibility = b != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyB.Visibility = b == null ? Visibility.Visible : Visibility.Collapsed;
        BtnClearB.Visibility = b != null ? Visibility.Visible : Visibility.Collapsed;
        if (a != null) { NameA.Text = Fs.Leaf(a); PathA.Text = a; PathA.ToolTip = a; }
        if (b != null) { NameB.Text = Fs.Leaf(b); PathB.Text = b; PathB.ToolTip = b; }
        var any = a != null || b != null;
        BtnSwap.IsEnabled = any;
        BtnClearPair.IsEnabled = any;

        if (a == null || b == null)
        {
            CompareStatus.Text = any ? "请再选择一个文件进行比对" : "";
            CompareStatus.Foreground = Ui.Brush("TextSecondaryBrush");
            CompareDetail.Text = "";
            return;
        }
        var x = Fs.FactOf(a);
        var y = Fs.FactOf(b);
        if (x == null || y == null || !x.File || !y.File)
        {
            CompareStatus.Text = "无法比对，请选择两个可访问的普通文件";
            CompareStatus.Foreground = Ui.Brush("AttentionBrush");
            CompareDetail.Text = "";
            return;
        }
        string text;
        var good = false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) text = "选择了同一路径";
        else if (x.ConfirmedLink(y)) { text = "两条路径指向同一文件"; good = true; }
        else if (x.Key == y.Key) text = "文件身份或链接数异常";
        else text = "文件身份不同";
        CompareStatus.Text = text;
        CompareStatus.Foreground = Ui.Brush(good ? "GoodBrush" : "AttentionBrush");
        CompareDetail.Text = $"A  {x.Key.Dev:X8} / {x.Key.Inode}      B  {y.Key.Dev:X8} / {y.Key.Inode}";
    }
}
