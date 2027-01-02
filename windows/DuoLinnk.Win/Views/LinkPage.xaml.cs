using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;

namespace DuoLinnk.Views;

public partial class LinkPage : UserControl
{
    private MainWindow _host = null!;

    private readonly List<SourceRef> _sources = new();
    private string? _dest;
    private Job? _plan;
    private bool? _linkHidden;
    private bool? _linkStrict;
    private Dictionary<string, LinkComparison> _conversions = new();
    private int _filter;
    private string _search = "";
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private List<LinkPreviewRow> _rows = new();
    private LinkTotals _totals = new();
    private CancellationTokenSource? _previewCts;

    // 进行中工作区
    private LinkRequest? _active;
    private readonly List<LinkRequest> _queue = new();
    private readonly List<LinkSummary> _results = new();
    private bool _showing, _paused, _hold, _cancelling, _shuttingDown;
    private LinkProgress _sample = new();
    private readonly List<double> _rates = new();
    private double _lastRateTime;
    private int _lastMade;
    private Gate? _gate;
    private CancellationTokenSource? _cts;

    public event Action? MiniUpdated;

    public LinkPage()
    {
        InitializeComponent();
    }

    public void Init(MainWindow host)
    {
        _host = host;
        _dest = host.Prefs.DefaultDestination;
        if (_dest != null && !Fs.IsDir(_dest)) _dest = null;

        LinkFilterSegment.SetItems("全部", "待创建", "已关联", "异常");
        LinkFilterSegment.SelectionChanged += i => { _filter = i; RefreshRows(); };
        LinkSearch.Prompt = "搜索文件名或路径";
        LinkSearch.TextChangedAction += term => { _search = term; RefreshRows(); };
        LinkList.ItemsSource = _rows;

        RenderLocations();
        RenderPlan();
        ApplyView();
        UpdateStorageStatus();
    }

    public bool ShowingTransfers => _showing;
    public int PendingCount => _queue.Count + (_active == null ? 0 : 1);
    public bool HasActive => PendingCount > 0;

    public void SetShowing(bool show)
    {
        _showing = show;
        ApplyView();
        _host.RefreshHeader();
    }

    /// <summary>由查询页面「带入创建」：追加来源并重新预检。</summary>
    public void AddExternal(IEnumerable<SourceRef> sources)
    {
        var added = false;
        foreach (var src in sources)
        {
            if (!Fs.Exists(src.Url)) continue;
            var url = Fs.Norm(src.Url);
            if (_sources.Any(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase))) continue;
            _sources.Add(new SourceRef { Url = url, Prefix = src.Prefix });
            added = true;
        }
        if (_dest == null)
        {
            _dest = _host.Prefs.DefaultDestination;
            if (_dest != null && !Fs.IsDir(_dest)) _dest = null;
        }
        if (added || _sources.Count > 0) Preview();
    }

    public (bool Active, double Fraction, bool Paused, string Speed, string Remaining) MiniState()
    {
        if (_active == null) return (false, 0, false, "", "");
        var total = Math.Max(1, _active.Plan.Entries.Count);
        var fraction = Math.Min(1, (double)_sample.Done / total);
        var speed = _rates.Count > 0 ? _rates[^1] : 0;
        var speedText = _paused || speed <= 0 ? "—" : $"{Math.Round(speed)} 个/秒";
        var remain = speed > 0 && !_paused ? $"剩余 {Math.Ceiling(Math.Max(0, _active.Total - _sample.Made) / speed)} 秒" : "";
        return (true, fraction, _paused, speedText, remain);
    }

    /// <summary>由历史「继续创建」载入新的草稿。</summary>
    public void LoadPlan(Job plan)
    {
        _previewCts?.Cancel();
        _sources.Clear();
        _sources.AddRange(plan.Sources.Select(s => new SourceRef { Url = s.Url, Prefix = s.Prefix }));
        _dest = plan.Dest;
        _conversions.Clear();
        _linkHidden = plan.SkipHidden;
        _linkStrict = false;
        _plan = plan;
        _showing = false;
        ApplyView();
        RenderLocations();
        RenderPlan();
        _host.RefreshHeader();
    }

    // ───────────────────────────── 来源与目标 ─────────────────────────────

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) AddSources(paths);
        e.Handled = true;
    }

    private void SourceRow_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) AddSources(paths);
        e.Handled = true;
    }

    private void DestRow_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            if (paths.Length == 1 && Fs.IsDir(paths[0])) { _dest = Fs.Norm(paths[0]); Preview(); }
            else _host.Error("请选择一个可写的目标文件夹。");
        }
        e.Handled = true;
    }

    private void AddSources(IEnumerable<string> paths)
    {
        var added = false;
        foreach (var raw in paths)
        {
            if (!Fs.Exists(raw)) { _host.Error("来源不可用 · " + raw); continue; }
            var path = Fs.Norm(raw);
            if (_sources.Any(s => string.Equals(s.Url, path, StringComparison.OrdinalIgnoreCase))) continue;
            _sources.Add(new SourceRef { Url = path });
            added = true;
        }
        if (added) Preview();
    }

    private void BtnAddSource_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnAddSource };
        var files = new MenuItem { Header = "选择文件…" };
        files.Click += (_, _) => { var list = _host.PickFiles("添加来源", true); if (list.Count > 0) AddSources(list); };
        var folders = new MenuItem { Header = "选择文件夹…" };
        folders.Click += (_, _) => { var list = _host.PickFolders("添加来源", true); if (list.Count > 0) AddSources(list); };
        menu.Items.Add(files);
        menu.Items.Add(folders);
        menu.IsOpen = true;
    }

    private void BtnSourceRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_sources.Count > 0) _sources.RemoveAt(0);
        Preview();
    }

    private void BtnSourceReveal_Click(object sender, RoutedEventArgs e)
    {
        if (_sources.Count > 0) Ui.Reveal(_sources[0].Url);
    }

    private void BtnDestReveal_Click(object sender, RoutedEventArgs e)
    {
        if (_dest != null) Ui.Reveal(_dest);
    }

    private void BtnPickDest_Click(object sender, RoutedEventArgs e)
    {
        var dir = _host.PickFolder("选择目标目录");
        if (dir != null) { _dest = Fs.Norm(dir); Preview(); }
    }

    private void BtnSourceManage_Click(object sender, RoutedEventArgs e)
    {
        var window = new Window
        {
            Title = "来源", Width = 600, Height = 420, Owner = _host, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ui.Brush("WindowBgBrush"), ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            FontFamily = (FontFamily)FindResource("UiFont")
        };
        var panel = new DockPanel { Margin = new Thickness(18) };
        var list = new ListBox { Style = (Style)FindResource("MacList"), Margin = new Thickness(0, 8, 0, 12) };
        foreach (var s in _sources.ToList())
        {
            var source = s;
            var row = new Grid { Height = 46, Margin = new Thickness(8, 0, 8, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = Fs.Leaf(source.Url), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = source.Url, FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var remove = new Button { Content = "移除", Style = (Style)FindResource("PillButton"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 0); Grid.SetColumn(remove, 1);
            row.Children.Add(text); row.Children.Add(remove);
            var item = new ListBoxItem { Content = row, Style = (Style)FindResource("MacRow"), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            remove.Click += (_, _) => { _sources.Remove(source); list.Items.Remove(item); };
            list.Items.Add(item);
        }
        var done = new Button { Content = "完成", Style = (Style)FindResource("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Right };
        done.Click += (_, _) => window.Close();
        DockPanel.SetDock(done, Dock.Bottom);
        panel.Children.Add(done);
        panel.Children.Add(list);
        window.Content = panel;
        window.ShowDialog();
        Preview();
    }

    // ───────────────────────────── 预检 ─────────────────────────────

    private void BtnLinkAdvanced_Click(object sender, RoutedEventArgs e)
    {
        ChkSkipHidden.IsChecked = _linkHidden ?? _host.Prefs.SkipHidden;
        ChkStrictConflict.IsChecked = _linkStrict ?? _host.Prefs.StopOnConflict;
        AdvPopup.IsOpen = true;
    }

    private void AdvOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        _linkHidden = ChkSkipHidden.IsChecked == true;
        _linkStrict = ChkStrictConflict.IsChecked == true;
        Preview();
    }

    private void Preview()
    {
        _previewCts?.Cancel();
        if (_dest == null || _sources.Count == 0)
        {
            _plan = null;
            RenderLocations();
            RenderPlan();
            return;
        }
        var sources = _sources.Select(s => new SourceRef { Url = s.Url, Prefix = s.Prefix }).ToList();
        var dest = _dest;
        var hidden = _linkHidden ?? _host.Prefs.SkipHidden;
        var strict = _linkStrict ?? _host.Prefs.StopOnConflict;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        RenderLocations();
        Task.Run(() =>
        {
            try { return (job: new LinkEngine().Plan(sources, dest, hidden, strict), error: ""); }
            catch (Exception ex) { return (job: (Job?)null, error: ex.Message); }
        }).ContinueWith(t =>
        {
            cts.Token.ThrowIfCancellationRequested();
            Dispatcher.Invoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                if (t.Result.job != null) { _plan = t.Result.job; _conversions.Clear(); }
                else { _plan = null; _host.Error(t.Result.error); }
                RenderPlan();
            });
        }, cts.Token, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void BtnRefreshPreflight_Click(object sender, RoutedEventArgs e) => Preview();

    // ───────────────────────────── 渲染 ─────────────────────────────

    private void RenderLocations()
    {
        var hasSource = _sources.Count > 0;
        SourceFilled.Visibility = hasSource ? Visibility.Visible : Visibility.Collapsed;
        SourceEmpty.Visibility = hasSource ? Visibility.Collapsed : Visibility.Visible;
        if (hasSource)
        {
            var first = _sources[0].Url;
            SourceName.Text = Fs.Leaf(first);
            SourcePath.Text = first;
            SourcePath.ToolTip = first;
            SourceGlyph.Text = Fs.IsDir(first) ? "\uE8B7" : "\uE7C3";
            BtnSourceManage.Visibility = _sources.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            BtnSourceManage.Content = $"共 {_sources.Count} 项";
        }

        var hasDest = _dest != null;
        DestFilled.Visibility = hasDest ? Visibility.Visible : Visibility.Collapsed;
        DestEmpty.Visibility = hasDest ? Visibility.Collapsed : Visibility.Visible;
        if (hasDest)
        {
            DestName.Text = Fs.Leaf(_dest!);
            DestPath.Text = _dest;
            DestPath.ToolTip = _dest;
        }
        BtnRefreshPreflight.Visibility = _plan != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateStorageStatus();
    }

    private void UpdateStorageStatus()
    {
        StorageStatus.Children.Clear();
        var dest = _plan?.Dest ?? _dest;
        if (dest == null || !Fs.IsDir(dest)) return;
        var format = Fs.Format(dest);
        var destSerial = Fs.VolumeSerialOf(dest);
        var same = _plan?.Sources.All(s => Fs.VolumeSerialOf(s.Url) == destSerial) ?? _sources.All(s => Fs.VolumeSerialOf(s.Url) == destSerial);
        var good = Ui.Brush("GoodBrush");
        var attention = Ui.Brush("AttentionBrush");

        void Add(string text, Brush brush)
        {
            StorageStatus.Children.Add(new TextBlock
            {
                Text = text, FontSize = 12.5, Foreground = brush, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center
            });
        }
        Add((same ? "✓ " : "✕ ") + $"同一存储卷 ({format})", same ? good : attention);
        var supports = format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || format.Equals("ReFS", StringComparison.OrdinalIgnoreCase);
        Add((supports ? "✓ " : "? ") + (supports ? "支持硬链接" : "硬链接支持待确认"), supports ? good : attention);
        Add((Fs.Writable(dest) ? "✓ " : "✕ ") + "目标可写", Fs.Writable(dest) ? good : attention);
    }

    private void RenderPlan()
    {
        var hasPlan = _plan != null;
        EmptyPreview.Visibility = hasPlan ? Visibility.Collapsed : Visibility.Visible;
        PreviewArea.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        BtnRefreshPreflight.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        LinkFooterNotice.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        BtnClearLinks.IsEnabled = _sources.Count > 0 || _dest != null;
        UpdateStorageStatus();
        if (!hasPlan)
        {
            BtnCreateLinks.Content = "创建硬链接";
            BtnCreateLinks.IsEnabled = false;
            LinkList.ItemsSource = null;
            return;
        }

        var plan = _plan!;
        if (plan.Sources.Count == 1)
        {
            var source = plan.Sources[0];
            var basePath = source.Prefix.Length > 0 ? Path.Combine(plan.Dest, source.Prefix) : plan.Dest;
            PreviewFinalPath.Text = Path.Combine(basePath, Fs.Leaf(source.Url));
        }
        else PreviewFinalPath.Text = plan.Dest;
        PreviewFinalPath.ToolTip = PreviewFinalPath.Text;

        ComputeTotals();
        var strict = _linkStrict ?? _host.Prefs.StopOnConflict;
        var block = strict && _totals.Conflicts > _conversions.Count;
        var count = _totals.Pending + _conversions.Count;
        LinkConflictText.Text = $"冲突 {_totals.Conflicts} · 转换 {_conversions.Count}";
        LinkFooterNotice.Visibility = _totals.Conflicts > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnHandleConflicts.Visibility = _totals.Conflicts > 0 ? Visibility.Visible : Visibility.Collapsed;

        BtnCreateLinks.Content = block ? "请先处理冲突"
            : count == 0 && _totals.Dirs > 0 ? "创建目录"
            : count == 1 ? "创建一个硬链接"
            : $"创建 {count} 个硬链接";
        BtnCreateLinks.IsEnabled = !block && !(count == 0 && _totals.Dirs == 0);

        // 筛选分段上的异常计数
        var issues = Math.Max(0, _totals.Issues - _conversions.Count);
        LinkFilterSegment.SetLabel(3, "异常 " + issues);
        RefreshRows();
    }

    private void ComputeTotals()
    {
        var t = new LinkTotals();
        if (_plan == null) { _totals = t; return; }
        foreach (var e in _plan.Entries)
        {
            if (!e.Dir) t.Files++;
            if (e.Conflict) t.Conflicts++;
            var approved = _conversions.ContainsKey(e.Dst);
            switch (e.Result)
            {
                case "待创建": t.Pending++; t.Size += e.LogicalBytes ?? 0; break;
                case "已关联": t.Existing++; break;
                case "目录": t.Dirs++; break;
                case "合并": break;
                default: t.Issues++; if (approved) { t.Pending++; t.Size += e.LogicalBytes ?? 0; } break;
            }
        }
        _totals = t;

        StatTotal.Text = t.Files.ToString("N0");
        StatPending.Text = (_totals.Pending + _conversions.Count).ToString("N0");
        StatLinked.Text = t.Existing.ToString("N0");
        var size = t.Size + _conversions.Keys.Where(k => _conversions[k] != null).Sum(k => _plan.Entries.FirstOrDefault(e => e.Dst == k)?.LogicalBytes ?? 0);
        StatSaved.Text = Fmt.Bytes(size);
    }

    private void RefreshRows()
    {
        if (_plan == null) { _rows = new List<LinkPreviewRow>(); LinkList.ItemsSource = null; return; }
        var job = _plan;
        var term = _search.Trim();
        var tree = _filter == 0 && term.Length == 0;
        var rows = new List<LinkPreviewRow>();
        string? hidden = null;
        var prefixLen = job.Dest.Length + 1;

        for (var i = 0; i < job.Entries.Count; i++)
        {
            var e = job.Entries[i];
            var path = e.Dst;
            var group = e.Result switch
            {
                "待创建" => 1,
                "已关联" => 2,
                "目录" or "合并" => 0,
                _ => _conversions.ContainsKey(path) ? 1 : 3
            };
            if (_filter != 0 && group != _filter) continue;
            if (term.Length > 0 && !path.Contains(term, StringComparison.OrdinalIgnoreCase) && !e.Src.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            if (tree)
            {
                if (hidden != null && path.StartsWith(hidden + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (_collapsed.Contains(path) && e.Dir) hidden = path;
            }

            var relative = path.Length > prefixLen ? path[prefixLen..] : path;
            var approved = _conversions.ContainsKey(path);
            var normal = e.Result is "待创建" or "已关联" or "目录" or "合并";
            var statusText = approved ? "备份后转换" : e.Result;
            Brush statusBrush = approved || e.Result == "已关联" ? Ui.Brush("GoodBrush")
                : !normal ? Ui.Brush("AttentionBrush")
                : e.Dir ? Ui.Brush("TextSecondaryBrush") : Ui.Brush("AccentBrush");
            var depth = Math.Min(6, relative.Count(ch => ch == '\\'));
            rows.Add(new LinkPreviewRow
            {
                Entry = e,
                Name = tree ? Fs.Leaf(path) : relative,
                SizeText = e.Dir ? "—" : e.LogicalBytes.HasValue ? Fmt.Bytes(e.LogicalBytes.Value) : "—",
                StatusText = statusText,
                StatusBrush = statusBrush,
                Tooltip = e.Src + " → " + path + " · " + e.Result,
                Icon = e.Dir ? "\uE8B7" : "\uE7C3",
                Indent = tree ? new Thickness(depth * 18, 0, 0, 0) : new Thickness(0),
                Chevron = _collapsed.Contains(path) ? "\uE76C" : "\uE70D",
                ChevronVisibility = tree && e.Dir ? Visibility.Visible : Visibility.Collapsed
            });
        }
        _rows = rows;
        LinkList.ItemsSource = _rows;
    }

    // ───────────────────────────── 预览交互 ─────────────────────────────

    private void RowReveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LinkPreviewRow row) Ui.Reveal(row.Entry.Src);
    }

    private void RowChevron_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LinkPreviewRow row)
        {
            if (!_collapsed.Remove(row.Entry.Dst)) _collapsed.Add(row.Entry.Dst);
            RefreshRows();
        }
        e.Handled = true;
    }

    private void BtnHandleConflicts_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null) return;
        var dialog = new LinkConflictsDialog(_host, _plan, _conversions, result =>
        {
            _conversions = result;
            RenderPlan();
        });
        dialog.ShowDialog();
    }

    private void BtnClearLinks_Click(object sender, RoutedEventArgs e)
    {
        _previewCts?.Cancel();
        _sources.Clear();
        _plan = null;
        _dest = _host.Prefs.DefaultDestination;
        if (_dest != null && !Fs.IsDir(_dest)) _dest = null;
        _conversions.Clear();
        _linkHidden = null;
        _linkStrict = null;
        RenderLocations();
        RenderPlan();
    }

    private void BtnCreateLinks_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null) return;
        if (_conversions.Count > 0)
        {
            var ok = ConfirmDialog.Show(_host, "确认备份后转为硬链接",
                "原目标将改名为同目录的 .backup 文件。转换后共享来源的内容和权限，修改会影响所有关联路径。",
                _conversions.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase), "确认并创建");
            if (!ok) return;
            EnqueueLinks(_plan.Id);
        }
        else EnqueueLinks();
    }

    // ───────────────────────────── 队列与执行 ─────────────────────────────

    private void EnqueueLinks(Guid? confirmed = null)
    {
        if (_shuttingDown) return;
        if (_plan == null) return;
        var job = _plan;
        if (job.Sources.Count != _sources.Count || !job.Sources.Zip(_sources).All(p => p.First.Url == p.Second.Url && p.First.Prefix == p.Second.Prefix)) return;
        if (job.Dest != _dest) return;
        if (_conversions.Count > 0 && confirmed != job.Id) return;
        var unresolved = job.Entries.Any(en => en.Conflict && !_conversions.ContainsKey(en.Dst));
        if (unresolved && (_linkStrict ?? _host.Prefs.StopOnConflict)) return;
        var total = job.Entries.Count(en => en.Result == "待创建") + _conversions.Count;
        if (total == 0 && !job.Entries.Any(en => en.Result == "目录")) return;

        _queue.Add(new LinkRequest
        {
            Plan = job, Record = _host.Prefs.Record, Approved = new Dictionary<string, LinkComparison>(_conversions), Total = total
        });
        ResetLinks();
        _showing = true;
        ApplyView();
        _host.RefreshHeader();
        NextLink();
    }

    private void ResetLinks()
    {
        _sources.Clear();
        _plan = null;
        _dest = _host.Prefs.DefaultDestination;
        if (_dest != null && !Fs.IsDir(_dest)) _dest = null;
        _conversions.Clear();
        _linkHidden = null;
        _linkStrict = null;
        RenderLocations();
        RenderPlan();
    }

    private void NextLink()
    {
        if (_shuttingDown || _active != null || _hold || _queue.Count == 0) return;
        var request = _queue[0];
        _queue.RemoveAt(0);
        _active = request;
        _paused = false;
        _cancelling = false;
        _sample = new LinkProgress();
        _rates.Clear();
        _lastMade = 0;
        _lastRateTime = Now;
        var gate = new Gate();
        var cts = new CancellationTokenSource();
        gate.Token = cts.Token;
        _gate = gate;
        _cts = cts;
        ApplyView();
        var engine = new LinkEngine();
        var uiTick = 0L;
        var clock = Stopwatch.StartNew();

        Task.Run(() =>
        {
            Job job;
            var error = "";
            try
            {
                job = engine.Execute(request.Plan, gate, request.Approved, p =>
                {
                    if (clock.ElapsedMilliseconds - uiTick < 80) return;
                    uiTick = clock.ElapsedMilliseconds;
                    Dispatcher.BeginInvoke(() => OnProgress(request.Id, p));
                }, null, request.Record);
            }
            catch (OperationCanceledException)
            {
                job = request.Plan;
                job.Status = "已取消";
            }
            catch (Exception ex)
            {
                job = request.Plan;
                job.Status = "中断";
                error = ex.Message;
            }
            Dispatcher.BeginInvoke(() => OnFinished(request, job, error));
        });
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private void OnProgress(Guid id, LinkProgress p)
    {
        if (_active?.Id != id) return;
        if (p.Done < _sample.Done) return;
        _sample = p;
        var now = Now;
        if (!_paused && now - _lastRateTime >= 1)
        {
            _rates.Add(Math.Max(0, (p.Made - _lastMade) / (now - _lastRateTime)));
            if (_rates.Count > 60) _rates.RemoveAt(0);
            _lastMade = p.Made;
            _lastRateTime = now;
        }
        UpdateActiveUi();
        MiniUpdated?.Invoke();
    }

    private void OnFinished(LinkRequest request, Job job, string error)
    {
        _cts?.Dispose();
        _cts = null;
        _gate = null;
        if (!request.Record && _active?.Id == request.Id)
        {
            // 未开启记录：不写入历史库
        }
        var backups = job.Entries.Where(en => en.LinkBackup != null).Select(en => en.Dst + " → " + en.LinkBackup).ToList();
        var counts = new LinkProgress
        {
            Current = _sample.Current, Done = job.Entries.Count,
            Made = job.Entries.Count(en => en.Result == "已创建"),
            Directories = job.Entries.Count(en => en.Result == "已建目录"),
            Skipped = job.Entries.Count(en => en.Result == "已关联"),
            Failed = job.Entries.Count(en => IsFailure(en))
        };
        var summary = new LinkSummary { Id = job.Id, Title = job.Name + " → " + Fs.Leaf(job.Dest), Status = job.Status, Counts = counts, Backups = backups, Message = error };
        _results.Insert(0, summary);
        _host.AddJob(job, persist: request.Record);
        _active = null;
        _paused = false;
        _cancelling = false;
        if (_queue.Count == 0) _hold = false;
        ApplyView();
        NextLink();
        MiniUpdated?.Invoke();
    }

    private static bool IsFailure(Entry e)
    {
        if (e.Result is "已创建" or "已建目录" or "已关联" or "合并" or "目录" or "待创建" or "同名冲突" or "类型冲突" or "上级目录冲突" or "占位项目冲突") return false;
        return true;
    }

    private void BtnPauseLinks_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        PauseLinks(!_paused);
    }

    private void PauseLinks(bool pause, bool all = false)
    {
        if (all || !pause) _hold = pause;
        _paused = pause;
        _lastRateTime = Now;
        _lastMade = _sample.Made;
        _gate?.SetPaused(pause);
        UpdateActiveUi();
        MiniUpdated?.Invoke();
        if (!pause) NextLink();
    }

    private void BtnCancelLinks_Click(object sender, RoutedEventArgs e) => RequestCancel();

    /// <summary>取消当前硬链接任务（窗口退出确认时也会调用），会结束关联的子进程。</summary>
    public void RequestCancel()
    {
        if (_cts == null) return;
        _cancelling = true;
        UpdateActiveUi();
        _gate?.SetPaused(false);
        _cts.Cancel();
    }

    /// <summary>应用退出时调用：清空等待队列并取消当前任务，之后不再自动启动下一个任务。</summary>
    public void Shutdown()
    {
        _shuttingDown = true;
        _queue.Clear();
        RequestCancel();
    }

    private void BtnPauseAll_Click(object sender, RoutedEventArgs e) => PauseLinks(!_hold, true);

    private void BtnNewLinks_Click(object sender, RoutedEventArgs e)
    {
        _showing = false;
        ApplyView();
        _host.RefreshHeader();
    }

    private void BtnViewLinkHistory_Click(object sender, RoutedEventArgs e)
    {
        _host.OpenLinkHistory();
    }

    private void BtnRemoveQueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Guid id)
        {
            _queue.RemoveAll(q => q.Id == id);
            if (_queue.Count == 0 && _active == null) { _hold = false; _paused = false; }
            ApplyView();
            _host.RefreshHeader();
        }
    }

    // ───────────────────────────── 视图切换 ─────────────────────────────

    private void ApplyView()
    {
        DraftView.Visibility = _showing ? Visibility.Collapsed : Visibility.Visible;
        TransfersView.Visibility = _showing ? Visibility.Visible : Visibility.Collapsed;

        if (_showing)
        {
            var hasAny = _active != null || _results.Count > 0 || _queue.Count > 0;
            EmptyTransfers.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
            ActiveSection.Visibility = _active != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateActiveUi();
            RenderQueueAndResults();
        }
    }

    private void RenderQueueAndResults()
    {
        QueueHeader.Visibility = _queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueHeader.Text = $"等待中 · {_queue.Count}";
        QueueSection.Children.Clear();
        foreach (var q in _queue)
        {
            var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = "\uE8B7", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18, Foreground = (Brush)FindResource("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
            var title = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = q.Plan.Name + " → " + Fs.Leaf(q.Plan.Dest), FontWeight = FontWeights.SemiBold, FontSize = 14 });
            title.Children.Add(new TextBlock { Text = q.Plan.Dest, FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 });
            left.Children.Add(title);
            var count = new TextBlock { Text = $"{q.Total} 个硬链接", FontSize = 13, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
            var cancel = new Button { Content = "取消排队", Style = (Style)FindResource("PillButton"), Tag = q.Id, VerticalAlignment = VerticalAlignment.Center };
            cancel.Click += BtnRemoveQueue_Click;
            Grid.SetColumn(count, 1); Grid.SetColumn(cancel, 2);
            grid.Children.Add(left); grid.Children.Add(count); grid.Children.Add(cancel);
            card.Child = grid;
            QueueSection.Children.Add(card);
        }

        ResultsHeader.Visibility = _results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultsSection.Children.Clear();
        foreach (var result in _results)
        {
            var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 0, 10) };
            var stack = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = result.Title, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var status = new TextBlock
            {
                Text = result.Status, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Foreground = result.Status == "成功" ? (Brush)FindResource("GoodBrush") : (Brush)FindResource("AttentionBrush")
            };
            Grid.SetColumn(status, 1);
            head.Children.Add(status);
            if (_host.HasJob(result.Id))
            {
                var detail = new Button { Content = "查看详情", Style = (Style)FindResource("LinkButton"), Margin = new Thickness(10, 0, 0, 0) };
                var resultId = result.Id;
                detail.Click += (_, _) => _host.OpenLinkHistory(resultId);
                Grid.SetColumn(detail, 2);
                head.Children.Add(detail);
            }
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock
            {
                Text = $"创建 {result.Counts.Made} · 目录 {result.Counts.Directories} · 跳过 {result.Counts.Skipped} · 失败 {result.Counts.Failed}",
                FontSize = 13, Margin = new Thickness(0, 8, 0, 0)
            });
            if (result.Message.Length > 0)
                stack.Children.Add(new TextBlock { Text = result.Message, Foreground = (Brush)FindResource("AttentionBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            if (result.Backups.Count > 0)
            {
                stack.Children.Add(new TextBlock { Text = "原文件备份", FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), Margin = new Thickness(0, 8, 0, 2) });
                foreach (var line in result.Backups)
                    stack.Children.Add(new TextBlock { Text = line, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextSecondaryBrush") });
            }
            card.Child = stack;
            ResultsSection.Children.Add(card);
        }
    }

    private void UpdateActiveUi()
    {
        if (_active == null) return;
        ActiveName.Text = _active.Plan.Name + " → " + Fs.Leaf(_active.Plan.Dest);
        ActiveSub.Text = _active.Plan.Dest;
        ActiveSub.ToolTip = _active.Plan.Dest;
        ActiveTitle.Text = _cancelling ? "正在取消…" : _paused ? "已暂停" : "正在创建";
        BtnPauseLinks.Content = _paused ? "继续" : "暂停";
        BtnPauseLinks.IsEnabled = !_cancelling;
        BtnCancelLinks.IsEnabled = !_cancelling;
        ActiveCurrentFile.Text = _sample.Current;

        var total = _active.Plan.Entries.Count;
        var fraction = Math.Min(1, (double)_sample.Done / Math.Max(1, total));
        ActivePercent.Text = $"{Math.Round(fraction * 100)}%";
        ActiveProgress.Value = fraction;
        ActiveCountText.Text = $"已创建 {_sample.Made} / {_active.Total} 个硬链接";
        TrMade.Text = _sample.Made.ToString("N0");
        TrPending.Text = Math.Max(0, _active.Total - _sample.Made - _sample.Failed).ToString("N0");
        TrSkipped.Text = _sample.Skipped.ToString("N0");
        TrFailed.Text = _sample.Failed.ToString("N0");
        var speed = _rates.Count > 0 ? _rates[^1] : 0;
        LinkSpeedText.Text = _paused || speed <= 0 ? "—" : $"{Math.Round(speed)} 个/秒";
        ActiveRemainText.Text = speed > 0 && !_paused ? $"剩余 {Math.Ceiling(Math.Max(0, _active.Total - _sample.Made) / speed)} 秒" : "";
        LinkGraph.SetSamples(_rates.ToList());
        BtnPauseAll.Content = _hold ? "全部继续" : "全部暂停";
        BtnPauseAll.Visibility = PendingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

internal sealed class LinkRequest
{
    public Job Plan { get; init; } = null!;
    public bool Record { get; init; }
    public Dictionary<string, LinkComparison> Approved { get; init; } = new();
    public int Total { get; init; }
    public Guid Id => Plan.Id;
}

internal sealed class LinkSummary
{
    public Guid Id { get; init; }
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    public LinkProgress Counts { get; init; } = new();
    public List<string> Backups { get; init; } = new();
    public string Message { get; init; } = "";
}
