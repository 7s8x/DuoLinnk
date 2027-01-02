using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;
using DuoLinnk.Views;
using Microsoft.Win32;

namespace DuoLinnk;

public partial class MainWindow : Window
{
    public Prefs Prefs { get; }
    public List<Job> Jobs { get; }
    public List<CopyRecord> Copies { get; }

    private int _page;
    private bool _busy;
    private CancellationTokenSource? _busyCts;
    private readonly HashSet<Guid> _sessionJobs = new();

    protected override void OnClosing(CancelEventArgs e)
    {
        // 已在退出流程中（等待任务收尾后的再入）或没有任务在跑：直接关闭。
        if (_closing || !(PageLink.HasActive || PageCopy.HasActive || _busy))
        {
            base.OnClosing(e);
            return;
        }

        // 有任务进行中（含暂停的 robocopy / 硬链接创建）时先确认。
        e.Cancel = true;
        var ok = ConfirmDialog.Show(this, "退出 DuoLinnk",
            "任务正在进行，退出会取消当前任务并结束复制子进程。已完成的部分会保留。",
            null, "退出");
        if (!ok) return;

        // 停止队列调度 → 取消正在执行的任务（结束 robocopy 子进程树）→ 保存状态，
        // 等任务真正结束后再异步关闭窗口；不能在关闭事件中重入 Close()。
        _closing = true;
        PageLink.Shutdown();
        PageCopy.Shutdown();
        if (_busy) _busyCts?.Cancel();

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        var waited = 0;
        timer.Tick += (_, _) =>
        {
            waited += 120;
            var running = PageLink.HasActive || PageCopy.HasActive || _busy;
            if (running && waited < 15000) return;
            timer.Stop();
            Close();
        };
        timer.Start();
    }

    private bool _closing;

    public MainWindow()
    {
        Prefs = Prefs.Load();
        Jobs = Store.LoadJobs();
        Copies = Store.LoadCopies();
        InitializeComponent();
        StateChanged += (_, _) => UpdateWindowState();
        UpdateWindowState();

        LinkTabsSegment.SetItems("新建硬链接", "进行中");
        CopyTabsSegment.SetItems("新建复制", "进行中");
        HistoryTypeSegment.SetItems("硬链接", "复制");
        QueryModeSegment.SetItems("文件与目录", "双文件比对");

        PageLink.Init(this);
        PageCopy.Init(this);
        PageQuery.Init(this);
        PageHistory.Init(this);

        LinkTabsSegment.SelectionChanged += i => PageLink.SetShowing(i == 1);
        CopyTabsSegment.SelectionChanged += i => PageCopy.SetShowing(i == 1);
        HistoryTypeSegment.SelectionChanged += i => PageHistory.ShowCopies = i == 1;
        QueryModeSegment.SelectionChanged += i => PageQuery.SetCompare(i == 1);
        PageLink.MiniUpdated += UpdateMini;
        PageCopy.MiniUpdated += UpdateMini;

        var start = Prefs.Start;
        Navigate(start is >= 0 and <= 3 ? start : 1);

        // 清理到期记录（仅硬链接历史）
        var expired = Prefs.Expired(Jobs);
        if (expired.Count > 0)
        {
            foreach (var job in expired) { try { Store.ForgetJob(job.Id); } catch { } }
            Jobs.RemoveAll(j => expired.Any(e => e.Id == j.Id));
            PageHistory.OnJobsChanged();
        }
    }

    // ───────────────────────────── 导航 ─────────────────────────────

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && int.TryParse(tag, out var id)) Navigate(id);
    }

    public LinkPage LinkView => PageLink;
    public CopyPage CopyView => PageCopy;
    public QueryPage QueryView => PageQuery;
    public HistoryPage HistoryView => PageHistory;

    public void Navigate(int page)
    {
        _page = page;
        PageLink.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageCopy.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageQuery.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageHistory.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;

        HeaderTitle.Text = page switch { 1 => "硬链接", 3 => "复制", 0 => "查询", _ => "历史" };
        QueryModeSegment.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        LinkTabsSegment.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        HistoryTypeSegment.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
        CopyTabsSegment.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;

        UpdateNav();
        RefreshHeader();
        switch (page)
        {
            case 0: PageQuery.OnActivated(); break;
            case 2: PageHistory.OnActivated(); break;
            case 3: PageCopy.OnActivated(); break;
        }
    }

    public void OnPrefsChanged()
    {
        PageQuery.OnPrefsChanged();
        RefreshHeader();
    }

    private void UpdateNav()
    {
        var items = new[] { (NavLink, NavLinkIcon, 1), (NavCopy, NavCopyIcon, 3), (NavQuery, NavQueryIcon, 0), (NavHistory, NavHistoryIcon, 2) };
        var accent = Ui.Brush("AccentBrush");
        var primary = Ui.Brush("TextPrimaryBrush");
        var white = Brushes.White;
        foreach (var (button, icon, id) in items)
        {
            var on = id == _page;
            button.Background = on ? accent : Brushes.Transparent;
            button.Foreground = on ? white : primary;
            icon.Foreground = on ? white : accent;
        }
        foreach (var (badge, count) in new[] { (NavLinkBadge, NavLinkCount), (NavCopyBadge, NavCopyCount) })
        {
            var on = badge == NavLinkBadge ? _page == 1 : _page == 3;
            badge.Background = on ? new SolidColorBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF)) : new SolidColorBrush(Color.FromArgb(0x2E, 0x6B, 0x72, 0x80));
            count.Foreground = on ? white : primary;
        }
    }

    /// <summary>刷新页头分段状态、侧栏徽标与迷你进度卡。</summary>
    public void RefreshHeader()
    {
        LinkTabsSegment.Select(PageLink.ShowingTransfers ? 1 : 0);
        CopyTabsSegment.Select(PageCopy.ShowingTransfers ? 1 : 0);
        HistoryTypeSegment.Select(PageHistory.ShowCopies ? 1 : 0);
        QueryModeSegment.Select(PageQuery.Compare ? 1 : 0);

        var linkPending = PageLink.PendingCount;
        NavLinkBadge.Visibility = linkPending > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavLinkCount.Text = linkPending.ToString();
        var copyPending = PageCopy.PendingCount;
        NavCopyBadge.Visibility = copyPending > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavCopyCount.Text = copyPending.ToString();
        LinkTabsSegment.SetLabel(1, "进行中" + (linkPending > 0 ? "  " + linkPending : ""));
        CopyTabsSegment.SetLabel(1, "进行中" + (copyPending > 0 ? "  " + copyPending : ""));
        UpdateMini();
    }

    private void UpdateMini()
    {
        MiniPanel.Children.Clear();
        var link = PageLink.MiniState();
        if (link.Active) MiniPanel.Children.Add(BuildMini("硬链接", link.Fraction, link.Paused, "正在创建", link.Speed, link.Remaining, () =>
        {
            Navigate(1);
            PageLink.SetShowing(true);
        }));
        var copy = PageCopy.MiniState();
        if (copy.Active) MiniPanel.Children.Add(BuildMini("复制", copy.Fraction, copy.Paused, "正在复制", copy.Speed, copy.Remaining, () =>
        {
            Navigate(3);
            PageCopy.SetShowing(true);
        }));
    }

    private Button BuildMini(string kind, double fraction, bool paused, string runningTitle, string speed, string remaining, Action click)
    {
        var card = new Border
        {
            Style = (Style)FindResource("Card"), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand
        };
        var stack = new StackPanel();
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = paused ? "已暂停" : runningTitle, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        var percent = new TextBlock
        {
            Text = Math.Round(fraction * 100) + "%", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("AccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        head.Children.Add(percent);
        stack.Children.Add(head);
        stack.Children.Add(new ProgressBar
        {
            Style = (Style)FindResource("MacProgress"), Height = 6, Maximum = 1, Value = Math.Clamp(fraction, 0, 1),
            Margin = new Thickness(0, 8, 0, 6)
        });
        var foot = new Grid();
        foot.Children.Add(new TextBlock { Text = paused || speed.Length == 0 ? "—" : speed, FontSize = 11.5, Foreground = Ui.Brush("TextSecondaryBrush") });
        foot.Children.Add(new TextBlock
        {
            Text = paused || remaining.Length == 0 ? "—" : remaining, FontSize = 11.5, Foreground = Ui.Brush("TextSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Right
        });
        stack.Children.Add(foot);
        card.Child = stack;
        card.ToolTip = kind + "正在进行，点击查看";
        var button = new Button
        {
            Style = (Style)FindResource("LinkButton"), Padding = new Thickness(0), Content = card, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        button.Click += (_, _) => click();
        return button;
    }

    // ───────────────────────────── 标题栏 ─────────────────────────────

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* 忽略无法拖动的情形 */ }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateWindowState()
    {
        if (BtnMaximize == null) return;
        var maximized = WindowState == WindowState.Maximized;
        BtnMaximize.Content = maximized ? "\uE923" : "\uE922";
        BtnMaximize.ToolTip = maximized ? "向下还原" : "最大化";
    }

    private void CaptionClose_Click(object sender, RoutedEventArgs e) => Close();

    private void CaptionMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CaptionMax_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { Error("任务结束后可修改设置。"); return; }
        var window = new SettingsWindow(this) { Owner = this };
        window.ShowDialog();
        OnPrefsChanged();
    }

    // ───────────────────────────── Host 接口 ─────────────────────────────

    public void Error(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        AlertDialog.Show(this, message);
    }

    public List<string> PickFiles(string title, bool multi)
    {
        var dialog = new OpenFileDialog { Title = title, Multiselect = multi, CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileNames.ToList() : new List<string>();
    }

    public List<string> PickFolders(string title, bool multi)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = multi };
        return dialog.ShowDialog(this) == true ? dialog.FolderNames.ToList() : new List<string>();
    }

    public string? PickFolder(string title)
    {
        var list = PickFolders(title, false);
        return list.Count > 0 && list[0].Length > 0 ? list[0] : null;
    }

    public void AddJob(Job job, bool persist)
    {
        Jobs.RemoveAll(j => j.Id == job.Id);
        Jobs.Insert(0, job);
        if (persist)
        {
            try { Store.SaveJob(job); } catch (Exception ex) { Error(ex.Message); }
        }
        else _sessionJobs.Add(job.Id);
        PageHistory.OnJobsChanged();
    }

    public bool HasJob(Guid id) => Jobs.Any(j => j.Id == id);

    public bool IsTemporaryJob(Guid id) => _sessionJobs.Contains(id);

    public void ReplaceJob(Job job, bool persist)
    {
        var index = Jobs.FindIndex(j => j.Id == job.Id);
        if (index >= 0) Jobs[index] = job; else Jobs.Insert(0, job);
        if (persist && !IsTemporaryJob(job.Id))
        {
            try { Store.SaveJob(job); } catch (Exception ex) { Error(ex.Message); }
        }
        PageHistory.OnJobsChanged();
    }

    public void ReloadJobs()
    {
        Jobs.Clear();
        Jobs.AddRange(Store.LoadJobs());
        PageHistory.OnJobsChanged();
    }

    public void QueryPath(string path)
    {
        Navigate(0);
        PageQuery.ScanPaths(new[] { path });
    }

    public void ContinueLinkPlan(Job plan)
    {
        Navigate(1);
        PageLink.SetShowing(false);
        PageLink.LoadPlan(plan);
    }

    public void ForgetJob(Guid id)
    {
        Jobs.RemoveAll(j => j.Id == id);
        _sessionJobs.Remove(id);
        try { Store.ForgetJob(id); } catch (Exception ex) { Error(ex.Message); }
        PageHistory.OnJobsChanged();
    }

    public void OpenLinkHistory(Guid? id = null)
    {
        PageHistory.ShowCopies = false;
        Navigate(2);
        if (id.HasValue) PageHistory.SelectJob(id.Value);
    }

    public void OpenCopyHistory()
    {
        PageHistory.ShowCopies = true;
        RefreshHeader();
        Navigate(2);
    }

    public void OpenCopyFromRecord(CopyRecord record)
    {
        Navigate(3);
        PageCopy.LoadFromRecord(record);
    }

    public void AddCopyRecord(CopyRecord record, bool persist)
    {
        Copies.RemoveAll(r => r.Id == record.Id);
        Copies.Insert(0, record);
        if (persist)
        {
            try { Store.SaveCopy(record); } catch (Exception ex) { Error(ex.Message); }
        }
        PageHistory.OnCopiesChanged();
    }

    public void ForgetCopy(Guid id)
    {
        Copies.RemoveAll(r => r.Id == id);
        try { Store.ForgetCopy(id); } catch (Exception ex) { Error(ex.Message); }
        PageHistory.OnCopiesChanged();
    }

    /// <summary>在后台执行长任务，并在窗口底部显示进度与取消。</summary>
    public void RunTask<T>(string label, Func<CancellationToken, Action<string>, T> work, Action<T, bool> done)
    {
        if (_busy) { Error("已有任务正在进行，请等待完成。"); return; }
        var cts = new CancellationTokenSource();
        _busyCts = cts;
        _busy = true;
        BusyText.Text = label;
        BusyBar.Visibility = Visibility.Visible;
        BtnCancelBusy.IsEnabled = true;
        BtnCancelBusy.Content = "取消任务";

        void Report(string text)
        {
            if (cts.IsCancellationRequested) return;
            Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_busyCts, cts)) BusyText.Text = text; });
        }

        Task.Run(() =>
        {
            try { return (result: work(cts.Token, Report), error: "", cancelled: cts.IsCancellationRequested); }
            catch (OperationCanceledException) { return (result: default(T), error: "", cancelled: true); }
            catch (Exception ex) { return (result: default(T), error: ex.Message, cancelled: false); }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_busyCts, cts)) return;
            _busyCts = null;
            _busy = false;
            BusyBar.Visibility = Visibility.Collapsed;
            cts.Dispose();
            if (t.Result.error.Length > 0) Error(t.Result.error);
            else done(t.Result.result!, t.Result.cancelled);
        }));
    }

    public bool Busy => _busy;

    public void CarryToCopy(IEnumerable<string> paths)
    {
        Navigate(3);
        PageCopy.SetShowing(false);
        PageCopy.AddSources(paths);
    }

    public void CarryToLink(IEnumerable<SourceRef> sources)
    {
        Navigate(1);
        PageLink.SetShowing(false);
        PageLink.AddExternal(sources);
    }

    public void SetQueryCompare(bool compare)
    {
        QueryModeSegment.Select(compare ? 1 : 0);
    }

    private void BtnCancelBusy_Click(object sender, RoutedEventArgs e)
    {
        if (_busyCts == null) return;
        BtnCancelBusy.IsEnabled = false;
        BusyText.Text = "正在取消…";
        _busyCts.Cancel();
    }
}
