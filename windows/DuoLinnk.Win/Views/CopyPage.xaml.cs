using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;

namespace DuoLinnk.Views;

public partial class CopyPage : UserControl
{
    private MainWindow _host = null!;

    private readonly List<SourceRef> _sources = new();
    private string? _dest;
    private CopyOptions _options = new();
    private CopyPlan? _preview;
    private bool _planning;
    private string _problem = "";
    private CancellationTokenSource? _previewCts;
    private List<CopyRow> _rows = new();

    // 进行中
    private sealed class Request
    {
        public CopyPlan Plan = null!;
        public CopyRecord Record = null!;
        public bool Persist;
    }

    private sealed class CopySummary
    {
        public Guid Id { get; init; }
        public string Title { get; init; } = "";
        public string Status { get; init; } = "";
        public CopyProgress Progress { get; init; } = new();
        public int Skipped { get; init; }
        public string Dest { get; init; } = "";
        public string Message { get; init; } = "";
        public CopyRecord? Record { get; init; }
    }

    private Request? _active;
    private readonly List<CopyPlan> _queue = new();
    private readonly List<CopySummary> _results = new();
    private bool _showing, _paused, _cancelling, _shuttingDown;
    private CopyProgress _sample = new();
    private readonly List<double> _rates = new();
    private double _lastRateTime;
    private long _lastTransferred;
    private Gate? _gate;
    private CancellationTokenSource? _cts;

    public event Action? MiniUpdated;

    public CopyPage()
    {
        InitializeComponent();
    }

    public void Init(MainWindow host)
    {
        _host = host;
        _dest = host.Prefs.DefaultDestination;
        if (_dest != null && !Fs.IsDir(_dest)) _dest = null;
        CopyList.ItemsSource = _rows;
        RenderDraft();
        ApplyView();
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

    public void OnActivated() { }

    public (bool Active, double Fraction, bool Paused, string Speed, string Remaining) MiniState()
    {
        if (_active == null) return (false, 0, false, "", "");
        var fraction = Fraction();
        var speedText = _paused || _rates.Count == 0 ? "—" : Fmt.Bytes((long)_rates[^1]) + "/s";
        return (true, fraction, _paused, speedText, RemainingText());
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
            if (paths.Length == 1 && Fs.IsDir(paths[0])) { _dest = Fs.Norm(paths[0]); _showing = false; Preflight(); }
            else _host.Error("请选择一个目标文件夹。");
        }
        e.Handled = true;
    }

    public void AddSources(IEnumerable<string> paths)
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
        if (added)
        {
            _showing = false;
            Preflight();
        }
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
        Preflight();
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
        if (dir != null) { _dest = Fs.Norm(dir); _showing = false; Preflight(); }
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
        Preflight();
    }

    // ───────────────────────────── 预检 ─────────────────────────────

    private void BtnRecheck_Click(object sender, RoutedEventArgs e) => Preflight();

    private void Preflight()
    {
        _previewCts?.Cancel();
        if (_dest == null || _sources.Count == 0)
        {
            _preview = null;
            _planning = false;
            _problem = "";
            RenderDraft();
            return;
        }
        var sources = _sources.Select(s => new SourceRef { Url = s.Url, Prefix = s.Prefix }).ToList();
        var dest = _dest;
        var options = _options.Clone();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        _planning = true;
        _problem = "";
        RenderDraft();
        Task.Run(() =>
        {
            try { return (plan: new CopyEngine().Plan(sources, dest, options, cts.Token), error: ""); }
            catch (OperationCanceledException) { return (plan: (CopyPlan?)null, error: ""); }
            catch (Exception ex) { return (plan: (CopyPlan?)null, error: ex.Message); }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (cts.IsCancellationRequested) return;
            _planning = false;
            if (t.Result.plan != null) { _preview = t.Result.plan; _problem = ""; }
            else { _preview = null; _problem = t.Result.error; }
            RenderDraft();
        }));
    }

    private void BtnAdvanced_Click(object sender, RoutedEventArgs e)
    {
        var sources = _sources.Select(s => new SourceRef { Url = s.Url, Prefix = s.Prefix }).ToList();
        var dialog = new CopyAdvancedDialog(_host, sources, _dest, _options);
        if (dialog.ShowDialog() != true) return;
        var updated = dialog.Result;
        if (updated.Incremental == _options.Incremental && updated.Strict == _options.Strict && updated.Preserve == _options.Preserve &&
            updated.SkipHidden == _options.SkipHidden && updated.Resume == _options.Resume && updated.Retry == _options.Retry &&
            updated.Threads == _options.Threads && updated.Retries == _options.Retries && updated.WaitSeconds == _options.WaitSeconds) return;
        _options = updated;
        Preflight();
    }

    private void BtnHandleCopyConflicts_Click(object sender, RoutedEventArgs e) => OpenAllItems(true);

    private void BtnViewAllItems_Click(object sender, RoutedEventArgs e) => OpenAllItems(false);

    private void OpenAllItems(bool onlyIssues)
    {
        if (_preview == null) return;
        var dialog = new CopyAllItemsDialog(_host, _preview, onlyIssues, updated =>
        {
            _preview = updated;
            RenderDraft();
        });
        dialog.ShowDialog();
    }

    // ───────────────────────────── 渲染 ─────────────────────────────

    private static readonly Brush Accent = Ui.Brush("AccentBrush");

    private void RenderDraft()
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
            BtnSourceManage.Content = $"来源 ({_sources.Count})";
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

        var auto = _options.Automatic;
        ModeIcon.Text = auto ? "\uE945" : "\uE713";
        ModeText.Text = auto ? "自动选择复制方式，同名文件默认跳过。" : "自定义复制 · " + DescribeOptions(_options);

        ProblemText.Visibility = _problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProblemText.Text = _problem;

        BtnRecheck.IsEnabled = _sources.Count > 0 && _dest != null;
        var plan = _preview;
        PreviewArea.Visibility = plan != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyPreview.Visibility = plan != null ? Visibility.Collapsed : Visibility.Visible;
        if (plan == null)
        {
            EmptyHint.Text = _problem.Length > 0 ? _problem
                : _planning && _dest != null && _sources.Count > 0 ? "正在检查文件…"
                : "选择来源和目标后自动检查文件 · 实际写入由 robocopy 完成";
            EmptyHint.Foreground = _problem.Length > 0 ? Ui.Brush("AttentionBrush") : Ui.Brush("TextSecondaryBrush");
            BtnStartCopy.Content = _active == null && _queue.Count == 0 ? "开始复制" : "加入复制队列";
            BtnStartCopy.IsEnabled = false;
            ReplaceNoticePanel.Visibility = Visibility.Collapsed;
            CopyList.ItemsSource = null;
            _rows = new List<CopyRow>();
            return;
        }

        PreviewTitle.Text = plan.Title;
        PreviewTitle.ToolTip = plan.Title;
        StatCount.Text = plan.Count.ToString("N0");
        StatSize.Text = Fmt.Bytes(plan.Size);
        StatSkipped.Text = plan.Skipped.ToString("N0");
        StatFree.Text = plan.Free.HasValue ? Fmt.Bytes(plan.Free.Value) : "—";

        var hasReplaceable = plan.Items.Any(i => i.Replaceable);
        BtnHandleCopyConflicts.Visibility = hasReplaceable ? Visibility.Visible : Visibility.Collapsed;
        BtnViewAllItems.Visibility = plan.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var previewLen = plan.Dest.Length;
        _rows = plan.Items.Select(item =>
        {
            var rel = item.Dst.Length > previewLen ? item.Dst[previewLen..].TrimStart('\\') : item.Dst;
            return new CopyRow
            {
                Item = item,
                Icon = item.Dir ? "\uE8B7" : "\uE7C3",
                Name = rel,
                SizeText = item.Dir ? "—" : Fmt.Bytes(item.Size),
                StatusText = item.Status,
                StatusBrush = StatusBrushFor(item),
                Tooltip = item.Src + " → " + item.Dst + " · " + item.Status
            };
        }).ToList();
        CopyList.ItemsSource = _rows;
        ListEmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FooterNotice.Text = plan.Reason;

        var replacements = plan.Replacements.Count;
        ReplaceNoticePanel.Visibility = replacements > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReplaceNotice.Text = $"将备份并替换 {replacements} 项";
        ReplaceNoticePanel.ToolTip = string.Join("\n", plan.Replacements.Take(12).Select(i => i.Dst));

        BtnStartCopy.Content = _active == null && _queue.Count == 0 ? "开始复制" : "加入复制队列";
        BtnStartCopy.IsEnabled = plan.Ready;
    }

    private static string DescribeOptions(CopyOptions o)
    {
        var parts = new List<string> { o.Incremental ? "增量复制" : "全部文件" };
        if (o.Incremental && o.Strict) parts.Add("严格比对");
        if (!o.Preserve) parts.Add("不保留时间与权限");
        if (o.SkipHidden) parts.Add("跳过隐藏项目");
        if (!o.Resume) parts.Add("不续传");
        if (!o.Retry) parts.Add("不自动重试");
        if (o.Threads != 8) parts.Add($"{o.Threads} 线程");
        return string.Join(" · ", parts);
    }

    private static Brush StatusBrushFor(CopyItem item)
    {
        if (item.Pending) return item.Replace ? Ui.Brush("AttentionBrush") : Ui.Brush("AccentBrush");
        if (item.Dir) return item.Status is "目录" or "合并" ? Ui.Brush("TextSecondaryBrush") : Ui.Brush("AttentionBrush");
        return item.Status is "疑似相同" or "内容相同" or "同一文件，已跳过" ? Ui.Brush("TextSecondaryBrush") : Ui.Brush("AttentionBrush");
    }

    // ───────────────────────────── 队列与执行 ─────────────────────────────

    private void BtnStartCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_preview == null || !_preview.Ready) return;
        if (_preview.Replacements.Count > 0)
        {
            var lines = _preview.Replacements.Select(i => i.Dst).ToList();
            var ok = ConfirmDialog.Show(_host, "确认备份并替换",
                "逐项校验新副本，将原文件保留为同目录的 DuoLinnk-<GUID>.backup 文件。其他硬链接仍指向原文件。",
                lines, $"确认替换 {lines.Count} 项");
            if (!ok) return;
        }
        EnqueueCopy();
    }

    private void EnqueueCopy()
    {
        if (_shuttingDown || _preview == null || !_preview.Ready) return;
        var plan = _preview;
        _queue.Add(plan);
        ResetDraft();
        _showing = true;
        ApplyView();
        _host.RefreshHeader();
        NextCopy();
    }

    private void ResetDraft()
    {
        _previewCts?.Cancel();
        _sources.Clear();
        _dest = _host.Prefs.DefaultDestination;
        if (_dest != null && !Fs.IsDir(_dest)) _dest = null;
        _options = new CopyOptions();
        _preview = null;
        _planning = false;
        _problem = "";
        RenderDraft();
    }

    private void NextCopy()
    {
        if (_shuttingDown || _active != null || _queue.Count == 0) return;
        var plan = _queue[0];
        _queue.RemoveAt(0);
        var persist = _host.Prefs.Record;
        var record = new CopyRecord
        {
            Id = plan.Id, Date = DateTime.Now, Title = plan.Title, Dest = plan.Dest,
            SourcePaths = plan.Sources.Select(s => s.Url).ToList(), Status = "正在复制",
            Total = plan.Count, Writes = plan.Writes, Skipped = plan.Skipped, Options = plan.Options.Clone()
        };
        var request = new Request { Plan = plan, Record = record, Persist = persist };
        _active = request;
        _paused = false;
        _cancelling = false;
        _sample = new CopyProgress();
        _rates.Clear();
        _lastTransferred = 0;
        _lastRateTime = Now;
        var gate = new Gate();
        var cts = new CancellationTokenSource();
        gate.Token = cts.Token;
        _gate = gate;
        _cts = cts;
        ApplyView();

        var uiTick = 0L;
        var clock = Stopwatch.StartNew();
        Task.Run(() =>
        {
            CopyResult? result = null;
            var error = "";
            try
            {
                var engine = new CopyEngine();
                result = engine.Copy(plan, gate, record, p =>
                {
                    if (clock.ElapsedMilliseconds - uiTick < 120) return;
                    uiTick = clock.ElapsedMilliseconds;
                    Dispatcher.BeginInvoke(() => OnProgress(request, p));
                }, cts.Token,
                    // 替换流程会在移动原件前落盘恢复信息；保存失败会中止替换。
                    request.Persist ? new Action<CopyRecord>(r => Store.SaveCopy(r)) : null);
            }
            catch (Exception ex) { error = ex.Message; }
            Dispatcher.BeginInvoke(() => OnCopyFinished(request, result, error));
        });
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private void OnProgress(Request request, CopyProgress p)
    {
        if (!ReferenceEquals(_active, request)) return;
        if (p.Finished < _sample.Finished && p.Transferred < _sample.Transferred) return;
        _sample = p;
        var now = Now;
        if (!_paused && now - _lastRateTime >= 1)
        {
            _rates.Add(Math.Max(0, (p.Transferred - _lastTransferred) / (now - _lastRateTime)));
            if (_rates.Count > 60) _rates.RemoveAt(0);
            _lastTransferred = p.Transferred;
            _lastRateTime = now;
        }
        UpdateActiveUi();
        MiniUpdated?.Invoke();
    }

    private void OnCopyFinished(Request request, CopyResult? result, string error)
    {
        _cts?.Dispose();
        _cts = null;
        _gate = null;
        var record = request.Record;
        var progress = result?.Progress ?? _sample;
        var status = result?.Status ?? (error.Length > 0 ? "复制有错误" : "已取消");
        if (error.Length > 0)
        {
            progress.Notes.Insert(0, error);
            progress.Failed = Math.Max(1, progress.Failed);
        }
        record.Status = status;
        var summary = new CopySummary
        {
            Id = request.Plan.Id, Title = request.Plan.Title, Status = status, Progress = progress, Skipped = request.Plan.Skipped,
            Dest = request.Plan.Dest, Message = error, Record = request.Persist ? record : null
        };
        _results.Insert(0, summary);
        if (request.Persist) _host.AddCopyRecord(record, true);
        _active = null;
        _paused = false;
        _cancelling = false;
        ApplyView();
        NextCopy();
        MiniUpdated?.Invoke();
    }

    private void BtnPauseCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        PauseCopy(!_paused);
    }

    private void PauseCopy(bool pause)
    {
        _paused = pause;
        _lastRateTime = Now;
        _lastTransferred = _sample.Transferred;
        _gate?.SetPaused(pause);
        UpdateActiveUi();
        MiniUpdated?.Invoke();
    }

    private void BtnCancelCopy_Click(object sender, RoutedEventArgs e) => RequestCancel();

    /// <summary>取消当前复制任务（窗口退出确认时也会调用），会结束 robocopy 子进程树。</summary>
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

    private void BtnViewCopyHistory_Click(object sender, RoutedEventArgs e) => _host.OpenCopyHistory();

    private void BtnNewCopy_Click(object sender, RoutedEventArgs e)
    {
        _showing = false;
        ApplyView();
        _host.RefreshHeader();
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
            left.Children.Add(new TextBlock { Text = "\uE8C8", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18, Foreground = (Brush)FindResource("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
            var title = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = q.Title, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            title.Children.Add(new TextBlock { Text = q.Dest, FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480 });
            left.Children.Add(title);
            var size = new TextBlock { Text = Fmt.Bytes(q.Size), FontSize = 13, Foreground = (Brush)FindResource("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
            var cancel = new Button { Content = "取消", Style = (Style)FindResource("PillButton"), Tag = q.Id, VerticalAlignment = VerticalAlignment.Center };
            cancel.Click += BtnRemoveQueue_Click;
            Grid.SetColumn(size, 1); Grid.SetColumn(cancel, 2);
            grid.Children.Add(left); grid.Children.Add(size); grid.Children.Add(cancel);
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
            var good = result.Status == "复制完成";
            var status = new TextBlock
            {
                Text = result.Status, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Foreground = good ? (Brush)FindResource("GoodBrush") : (Brush)FindResource("AttentionBrush")
            };
            Grid.SetColumn(status, 1);
            head.Children.Add(status);
            if (result.Record != null && !good)
            {
                var record = result.Record;
                var retry = new Button { Content = "重新复制", Style = (Style)FindResource("LinkButton"), Margin = new Thickness(10, 0, 0, 0) };
                retry.Click += (_, _) => _host.OpenCopyFromRecord(record);
                Grid.SetColumn(retry, 2);
                head.Children.Add(retry);
            }
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock
            {
                Text = $"文件 {result.Progress.Finished} · 新建目录 {result.Progress.Directories} · 跳过 {result.Skipped} · 失败 {result.Progress.Failed}",
                FontSize = 13, Margin = new Thickness(0, 8, 0, 0)
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"已写入 {Fmt.Bytes(result.Progress.Transferred)}" + (result.Progress.Retries > 0 ? $" · 自动重试 {result.Progress.Retries}" : ""),
                FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), Margin = new Thickness(0, 4, 0, 0)
            });
            if (result.Message.Length > 0)
                stack.Children.Add(new TextBlock { Text = result.Message, Foreground = (Brush)FindResource("AttentionBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            if (result.Progress.Backups.Count > 0)
            {
                stack.Children.Add(new TextBlock { Text = "原文件备份", FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), Margin = new Thickness(0, 8, 0, 2) });
                for (var i = 0; i < result.Progress.Backups.Count && i < 20; i++)
                {
                    var target = i < result.Progress.BackupTargets.Count ? result.Progress.BackupTargets[i] : "";
                    stack.Children.Add(new TextBlock
                    {
                        Text = target + " → " + result.Progress.Backups[i], FontSize = 12, TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)FindResource("TextSecondaryBrush")
                    });
                }
            }
            var notes = result.Progress.Notes.Where(n => n != result.Message).ToList();
            if (notes.Count > 0)
            {
                stack.Children.Add(new TextBlock { Text = "错误详情（前 100 项）", FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), Margin = new Thickness(0, 8, 0, 2) });
                foreach (var note in notes.Take(4))
                    stack.Children.Add(new TextBlock { Text = note, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextSecondaryBrush") });
            }
            card.Child = stack;
            ResultsSection.Children.Add(card);
        }
    }

    private void BtnRemoveQueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Guid id)
        {
            _queue.RemoveAll(q => q.Id == id);
            RenderQueueAndResults();
            _host.RefreshHeader();
        }
    }

    private double Fraction()
    {
        if (_active == null) return 0;
        var plan = _active.Plan;
        if (plan.Size > 0) return Math.Min(1, (double)_sample.Logical / plan.Size);
        return Math.Min(1, (double)(_sample.Finished + _sample.Directories) / Math.Max(1, plan.Count + plan.Folders));
    }

    private string RemainingText()
    {
        if (_active == null || _paused || _rates.Count == 0 || _rates[^1] <= 0) return "—";
        var remaining = Math.Max(0, _active.Plan.Writes - _sample.Transferred);
        return Fmt.Clock(TimeSpan.FromSeconds(remaining / _rates[^1]));
    }

    private void UpdateActiveUi()
    {
        if (_active == null) return;
        var plan = _active.Plan;
        ActiveName.Text = plan.Title;
        ActiveSub.Text = plan.Dest;
        ActiveSub.ToolTip = plan.Dest;
        ActiveTitle.Text = _cancelling ? "正在取消…" : _paused ? "已暂停" : "正在复制";
        BtnPauseCopy.Content = _paused ? "继续复制" : "暂停";
        BtnPauseCopy.IsEnabled = !_cancelling;
        BtnCancelCopy.IsEnabled = !_cancelling;
        ActiveFile.Text = _sample.File.Length > 0 ? _sample.File : "正在准备…";
        ActiveFile.ToolTip = _sample.File;
        var fraction = Fraction();
        ActivePercent.Text = $"{Math.Round(fraction * 100)}%";
        ActiveProgress.Value = fraction;
        ActiveBytes.Text = $"{Fmt.Bytes(_sample.Logical)} / {Fmt.Bytes(plan.Size)}   ·   {_sample.Finished} / {plan.Count}";
        ActiveRemain.Text = _paused ? "" : "预计剩余 " + RemainingText();
        ActiveRetries.Text = $"自动重试 {_sample.Retries}";
        var speed = _rates.Count > 0 ? _rates[^1] : 0;
        ActiveSpeed.Text = _paused || speed <= 0 ? "—" : Fmt.Bytes((long)speed) + "/s";
        CopyGraph.SetSamples(_rates.ToList());
    }

    public void LoadFromRecord(CopyRecord record)
    {
        _previewCts?.Cancel();
        _sources.Clear();
        foreach (var path in record.SourcePaths)
        {
            if (Fs.Exists(path)) _sources.Add(new SourceRef { Url = Fs.Norm(path) });
        }
        _dest = Fs.IsDir(record.Dest) ? Fs.Norm(record.Dest) : null;
        _options = (record.Options ?? new CopyOptions()).Clone();
        _preview = null;
        _problem = "";
        _planning = false;
        _showing = false;
        ApplyView();
        if (_sources.Count == 0) _host.Error("来源已不可用，无法重新复制。");
        Preflight();
        _host.RefreshHeader();
    }
}
