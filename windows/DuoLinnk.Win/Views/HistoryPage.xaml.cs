using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;

namespace DuoLinnk.Views;

public sealed class CopyHistoryRow
{
    public CopyRecord Record { get; init; } = null!;
    public string Title { get; init; } = "";
    public string DateText { get; init; } = "";
    public string FilesText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public Brush StatusBrush { get; init; } = Brushes.Black;
    public string Tooltip { get; init; } = "";
}

public partial class HistoryPage : UserControl
{
    private MainWindow _host = null!;
    private bool _showCopies;
    private int _linkFilter;
    private string _linkSearch = "";
    private int _detailFilter;
    private Guid? _selectedJobId;
    private string _copySearch = "";
    private Guid? _selectedCopyId;
    private List<HistoryRow> _linkRows = new();
    private List<CopyHistoryRow> _copyRows = new();
    private bool _suppress;

    public HistoryPage()
    {
        InitializeComponent();
    }

    public void Init(MainWindow host)
    {
        _host = host;
        LinkTaskFilter.SetItems("全部任务", "待处理", "待核验");
        LinkTaskFilter.SelectionChanged += i => { _linkFilter = i; RefreshLinkRows(); };
        LinkSearch.Prompt = "名称、路径、状态或创建日期";
        LinkSearch.ToolTip = "按创建日期搜索，例如 2026-12 或 2026-12-29";
        LinkSearch.TextChangedAction += term => { _linkSearch = term; RefreshLinkRows(); };
        DetailFilter.SetItems("全部明细", "待处理", "目标额外");
        DetailFilter.SelectionChanged += i => { _detailFilter = i; RefreshDetailList(); RefreshDetailBar(); };
        CopySearch.Prompt = "搜索名称或状态";
        CopySearch.TextChangedAction += term => { _copySearch = term; RefreshCopyRows(); };
        CopyRecordList.ItemsSource = _copyRows;
        UpdateViews();
        RefreshLinkRows();
        RefreshCopyRows();
    }

    public bool ShowCopies
    {
        get => _showCopies;
        set
        {
            if (_showCopies == value) return;
            _showCopies = value;
            UpdateViews();
            RefreshCopyRows();
            RefreshLinkRows();
        }
    }

    private void UpdateViews()
    {
        LinkHistoryView.Visibility = _showCopies ? Visibility.Collapsed : Visibility.Visible;
        CopyHistoryView.Visibility = _showCopies ? Visibility.Visible : Visibility.Collapsed;
    }

    public void OnActivated()
    {
        RefreshLinkRows();
        RefreshCopyRows();
    }

    public void OnJobsChanged()
    {
        if (_host == null) return;
        RefreshLinkRows();
    }

    public void OnCopiesChanged()
    {
        if (_host == null) return;
        RefreshCopyRows();
    }

    public void SelectJob(Guid id)
    {
        _selectedJobId = id;
        RefreshLinkRows();
    }

    private Job? SelectedJob()
    {
        return _selectedJobId.HasValue ? _host.Jobs.FirstOrDefault(j => j.Id == _selectedJobId.Value) : null;
    }

    // ───────────────────────────── 硬链接历史 ─────────────────────────────

    private void RefreshLinkRows()
    {
        if (_host == null) return;
        var jobs = _host.Jobs;
        IEnumerable<Job> filtered = jobs;
        if (_linkFilter == 1) filtered = filtered.Where(j => j.Problems > 0 || j.Status != "成功");
        else if (_linkFilter == 2) filtered = filtered.Where(j => j.Verified == null);
        var term = _linkSearch.Trim();
        if (term.Length > 0) filtered = filtered.Where(j => j.MatchesHistory(term));

        var attention = Ui.Brush("AttentionBrush");
        var good = Ui.Brush("GoodBrush");
        var secondary = Ui.Brush("TextSecondaryBrush");
        _linkRows = filtered.Select(j => new HistoryRow
        {
            Job = j,
            Name = j.Name,
            DateText = Fmt.Time(j.Date),
            FilesText = j.Files.Count.ToString("N0"),
            StatusText = j.Status,
            SummaryText = j.Summary,
            SummaryBrush = j.Verified == null ? secondary : j.Problems > 0 ? attention : good
        }).ToList();

        _suppress = true;
        LinkJobList.ItemsSource = _linkRows;
        var index = _linkRows.FindIndex(r => r.Job.Id == _selectedJobId);
        if (index < 0 && _linkRows.Count > 0)
        {
            index = 0;
            _selectedJobId = _linkRows[0].Job.Id;
        }
        if (index >= 0) LinkJobList.SelectedIndex = index; else _selectedJobId = null;
        _suppress = false;

        var visible = jobs.Count > 0 && _linkRows.Count > 0;
        LinkListArea.Visibility = jobs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyLink.Visibility = jobs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (jobs.Count > 0)
        {
            EmptyLinkTitle.Text = "没有匹配的任务";
            EmptyLinkCaption.Text = "请调整关键词或任务筛选条件";
        }
        else
        {
            EmptyLinkTitle.Text = "暂无任务";
            EmptyLinkCaption.Text = "完成创建后，可在这里查看报告和重新核验";
        }
        if (jobs.Count > 0 && !visible) EmptyLink.Visibility = Visibility.Visible;
        BtnVerifyAll.IsEnabled = jobs.Count > 0;
        RefreshLinkDetail();
    }

    private void LinkJobList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        _detailFilter = 0;
        DetailFilter.Select(0);
        _selectedJobId = (LinkJobList.SelectedItem as HistoryRow)?.Job.Id;
        RefreshLinkDetail();
    }

    private void RefreshLinkDetail()
    {
        if (_host == null) return;
        var job = SelectedJob();
        if (job == null)
        {
            LinkDetailCard.Visibility = Visibility.Collapsed;
            LinkDetailBar.Visibility = Visibility.Collapsed;
            return;
        }
        LinkDetailCard.Visibility = Visibility.Visible;
        LinkDetailBar.Visibility = Visibility.Visible;
        DetailName.Text = job.Name;
        DetailName.ToolTip = job.Name;
        DetailTemp.Visibility = _host.IsTemporaryJob(job.Id) ? Visibility.Visible : Visibility.Collapsed;
        DetailVerified.Text = job.Verified.HasValue ? "核验 · " + Fmt.Time(job.Verified.Value) : "";

        var source = job.Sources.FirstOrDefault();
        DetailSrcText.Text = source?.Url ?? "—";
        DetailSrcText.ToolTip = source?.Url;
        DetailSrcLabel.Text = $"来源 · 共 {job.Sources.Count} 项";
        DetailDstText.Text = job.Dest;
        DetailDstText.ToolTip = job.Dest;
        BtnDetailSrcReveal.IsEnabled = source != null;
        BtnDetailSrcCopy.IsEnabled = source != null;

        var measured = job.Verified.HasValue;
        DSLinked.Text = measured ? job.Files.Count(e => e.Check == "仍关联").ToString("N0") : "—";
        DSAdd.Text = measured ? job.Additions.ToString("N0") : "—";
        DSMissing.Text = measured ? (job.Candidates.Count - job.Additions).ToString("N0") : "—";
        DSExtra.Text = measured ? job.Extras.ToString("N0") : "—";
        DSOther.Text = measured ? Math.Max(0, job.Problems - job.Candidates.Count - job.Extras).ToString("N0") : "—";

        RefreshDetailList();
        RefreshDetailBar();
    }

    private void RefreshDetailBar()
    {
        var job = SelectedJob();
        if (job == null) return;
        var measured = job.Verified.HasValue;
        DetailNote.Text = !measured ? "待核验，核验后显示统计"
            : _detailFilter == 2 ? "额外文件仅供查看，不会删除或补链。"
            : job.RepairCount.HasValue && job.LastRepair.HasValue ? $"上次补建 {job.RepairCount} 项 · {Fmt.ShortTime(job.LastRepair.Value)}"
            : "核验来源新增和目标额外文件";
        BtnConversion.Visibility = job.ConversionRecords.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnContinue.Visibility = job.Resumable ? Visibility.Visible : Visibility.Collapsed;
        BtnRepair.Content = $"预览补链 ({job.Candidates.Count})";
        BtnRepair.IsEnabled = measured && job.Candidates.Count > 0;
    }

    private void RefreshDetailList()
    {
        var job = SelectedJob();
        if (job == null) { DetailList.ItemsSource = null; return; }
        var items = job.Inspection.Where(e => _detailFilter == 0 || (_detailFilter == 1 ? Job.IsAttention(e) : e.Check == "目标额外文件")).ToList();
        var prefix = job.Dest.Length;
        var good = Ui.Brush("GoodBrush");
        var attention = Ui.Brush("AttentionBrush");
        var secondary = Ui.Brush("TextSecondaryBrush");
        DetailList.ItemsSource = items.Select(e => new DetailRow
        {
            Entry = e,
            Icon = e.Dir ? "\uE8B7" : "\uE7C3",
            Relative = e.Dst.Length > prefix ? e.Dst[prefix..].TrimStart('\\') : e.Dst,
            ResultText = e.Result,
            CheckText = e.Check,
            CheckBrush = e.Check.Length == 0 ? secondary : e.Check is "仍关联" or "新增已关联" ? good : attention,
            Tooltip = e.Check == "目标额外文件" ? e.Dst : e.Src + " → " + e.Dst + (e.Check.Length > 0 ? " · " + e.Check : ""),
            HasBackup = e.LinkBackup != null && e.Linked,
            BackupPath = e.LinkBackup,
            Attention = Job.IsAttention(e),
            TargetOnly = e.Check == "目标额外文件"
        }).ToList();
        DetailEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // 明细行操作

    private void DetailReveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DetailRow row) return;
        Ui.Reveal(Fs.Exists(row.Entry.Dst) ? row.Entry.Dst : row.Entry.Src);
    }

    private void DetailBackup_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DetailRow row && row.BackupPath != null) Ui.Reveal(row.BackupPath);
    }

    private void DetailQuery_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DetailRow row) return;
        var path = row.TargetOnly || !Fs.Exists(row.Entry.Src) ? row.Entry.Dst : row.Entry.Src;
        _host.QueryPath(path);
    }

    private void BtnDetailSrcReveal_Click(object sender, RoutedEventArgs e)
    {
        var source = SelectedJob()?.Sources.FirstOrDefault();
        if (source != null) Ui.Reveal(source.Url);
    }

    private void BtnDetailSrcCopy_Click(object sender, RoutedEventArgs e)
    {
        var source = SelectedJob()?.Sources.FirstOrDefault();
        if (source != null && !Ui.CopyText(source.Url)) _host.Error("无法写入剪贴板。");
    }

    private void BtnDetailDstReveal_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job != null) Ui.Reveal(job.Dest);
    }

    private void BtnDetailDstCopy_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job != null && !Ui.CopyText(job.Dest)) _host.Error("无法写入剪贴板。");
    }

    private void BtnDetailMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnDetailMore };
        var forget = new MenuItem { Header = "忘记记录…" };
        forget.Click += (_, _) => ForgetSelectedJob();
        menu.Items.Add(forget);
        menu.IsOpen = true;
    }

    private void ForgetSelectedJob()
    {
        var job = SelectedJob();
        if (job == null) return;
        var ok = ConfirmDialog.Show(_host, "忘记这条历史记录？", "只移除记录，保留所有文件和硬链接。", null, "忘记");
        if (!ok) return;
        _selectedJobId = null;
        _host.ForgetJob(job.Id);
    }

    // 核验 / 补链 / 续建 / 转换

    private void VerifyJob(Job job, Action<bool>? done = null)
    {
        var persist = !_host.IsTemporaryJob(job.Id);
        _host.RunTask("正在核验…", (token, report) => new LinkEngine(report).Verify(job, token), (updated, cancelled) =>
        {
            if (updated == null) return;
            _host.ReplaceJob(updated, persist);
            done?.Invoke(true);
        });
    }

    private void BtnVerify_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job == null) return;
        VerifyJob(job);
    }

    private void BtnVerifyAll_Click(object sender, RoutedEventArgs e)
    {
        var jobs = _host.Jobs.ToList();
        if (jobs.Count == 0) return;
        var temp = jobs.Where(j => _host.IsTemporaryJob(j.Id)).Select(j => j.Id).ToHashSet();
        _host.RunTask("正在核验全部任务…", (token, report) =>
        {
            var engine = new LinkEngine(report);
            var updates = new List<Job>();
            foreach (var job in jobs)
            {
                token.ThrowIfCancellationRequested();
                var updated = engine.Verify(job, token);
                if (!temp.Contains(updated.Id))
                {
                    try { Store.SaveJob(updated); } catch { /* 稍后在界面提示 */ }
                }
                updates.Add(updated);
            }
            return updates;
        }, (updates, cancelled) =>
        {
            if (updates == null) return;
            foreach (var updated in updates) _host.ReplaceJob(updated, persist: false);
            var candidates = updates.Sum(u => u.Candidates.Count);
            _host.Error((cancelled ? "已停止" : "核验完成") + $" · {updates.Count}/{jobs.Count} 个任务，{candidates} 个文件可预览补链。");
        });
    }

    private void BtnRepair_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job == null || !job.Verified.HasValue) return;
        var sheet = new RepairSheetDialog(_host, job) { Owner = _host };
        if (sheet.ShowDialog() != true || sheet.Selected.Count == 0) return;
        var approved = sheet.Selected;
        var persist = !_host.IsTemporaryJob(job.Id);
        _host.RunTask("正在补建硬链接…", (token, report) =>
        {
            var gate = new Gate { Token = token };
            return new LinkEngine(report).Repair(job, approved, gate, record: persist);
        }, (result, cancelled) =>
        {
            if (result == null)
            {
                _host.ReloadJobs();
                return;
            }
            _host.ReplaceJob(result.Job, persist: false);
            var detail = result.Failed.Count > 0 ? "\n" + string.Join("\n", result.Failed.Take(4)) : "";
            _host.Error((cancelled ? "已取消，请重新核验" : "补链后已核验") + $" · 成功 {result.Count} 项，未完成 {result.Failed.Count} 项。{detail}");
        });
    }

    private void BtnContinue_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job == null || !job.Resumable) return;
        var ok = ConfirmDialog.Show(_host, "替换当前硬链接草稿？", "重新预检并生成新草稿，不沿用之前的转换授权。", null, "继续创建");
        if (!ok) return;
        _host.RunTask("正在重新预检…", (token, report) => new LinkEngine(report).ContinuePlan(job, token), (fresh, cancelled) =>
        {
            if (fresh == null) return;
            _host.ContinueLinkPlan(fresh);
        });
    }

    private void BtnConversion_Click(object sender, RoutedEventArgs e)
    {
        var job = SelectedJob();
        if (job == null) return;
        var dialog = new ConversionReviewDialog(_host, job) { Owner = _host };
        dialog.ShowDialog();
    }

    // ───────────────────────────── 复制历史 ─────────────────────────────

    private void RefreshCopyRows()
    {
        if (_host == null) return;
        var copies = _host.Copies;
        var term = _copySearch.Trim();
        var good = Ui.Brush("GoodBrush");
        var attention = Ui.Brush("AttentionBrush");
        _copyRows = copies.Where(r => term.Length == 0 || r.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Status.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(r => new CopyHistoryRow
            {
                Record = r,
                Title = r.Title,
                DateText = Fmt.Time(r.Date),
                FilesText = r.Total.ToString("N0"),
                StatusText = r.Status,
                StatusBrush = r.Status == "复制完成" ? good : attention,
                Tooltip = r.Title + "\n→ " + r.Dest
            }).ToList();
        _suppress = true;
        CopyRecordList.ItemsSource = null;
        CopyRecordList.ItemsSource = _copyRows;
        var index = _copyRows.FindIndex(r => r.Record.Id == _selectedCopyId);
        if (index < 0 && _copyRows.Count > 0)
        {
            index = 0;
            _selectedCopyId = _copyRows[0].Record.Id;
        }
        if (index >= 0) CopyRecordList.SelectedIndex = index; else _selectedCopyId = null;
        _suppress = false;

        CopyListArea.Visibility = copies.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyCopy.Visibility = copies.Count > 0 && _copyRows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyCopyTitle.Text = copies.Count > 0 ? "没有匹配的记录" : "暂无复制记录";
        EmptyCopyCaption.Text = copies.Count > 0 ? "请调整搜索关键词" : "启用历史记录后，已启动的复制任务会显示在这里";
        RefreshCopyDetail();
    }

    private void CopyRecordList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        _selectedCopyId = (CopyRecordList.SelectedItem as CopyHistoryRow)?.Record.Id;
        RefreshCopyDetail();
    }

    private void RefreshCopyDetail()
    {
        var record = _selectedCopyId.HasValue ? _host.Copies.FirstOrDefault(r => r.Id == _selectedCopyId.Value) : null;
        if (record == null)
        {
            CopyDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        CopyDetailCard.Visibility = Visibility.Visible;
        CDTitle.Text = record.Title;
        CDTitle.ToolTip = record.Title;
        CDStatus.Text = record.Status;
        CDStatus.Foreground = Ui.Brush(record.Status == "复制完成" ? "GoodBrush" : "AttentionBrush");
        CDMeta.Text = Fmt.Time(record.Date);
        CDDest.Text = "目标 · " + record.Dest;
        CDDest.ToolTip = record.Dest;
        CDFiles.Text = record.Files.ToString("N0");
        CDDirs.Text = record.Directories.ToString("N0");
        CDSkipped.Text = record.Skipped.ToString("N0");
        CDFailed.Text = record.Failed.ToString("N0");
        CDExit.Text = record.ExitCode.ToString();

        CDNotes.Children.Clear();
        var secondary = (Brush)FindResource("TextSecondaryBrush");
        var attention = (Brush)FindResource("AttentionBrush");
        if (record.Detail.Length > 0)
            CDNotes.Children.Add(new TextBlock { Text = record.Detail, FontSize = 12.5, Foreground = attention, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        if (record.Backups.Count > 0)
        {
            CDNotes.Children.Add(new TextBlock { Text = "原文件备份", FontSize = 12, Foreground = secondary, Margin = new Thickness(0, 4, 0, 2) });
            for (var i = 0; i < record.Backups.Count && i < 12; i++)
            {
                var target = i < record.BackupTargets.Count ? record.BackupTargets[i] : "";
                CDNotes.Children.Add(new TextBlock { Text = target + " → " + record.Backups[i], FontSize = 12, Foreground = secondary, TextWrapping = TextWrapping.Wrap });
            }
        }
        var notes = record.Notes.Where(n => n != record.Detail).ToList();
        if (notes.Count > 0)
        {
            CDNotes.Children.Add(new TextBlock { Text = "错误详情（前 100 项）", FontSize = 12, Foreground = secondary, Margin = new Thickness(0, 6, 0, 2) });
            foreach (var note in notes.Take(8))
                CDNotes.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = secondary, TextWrapping = TextWrapping.Wrap });
        }
    }

    private void BtnCopyRefresh_Click(object sender, RoutedEventArgs e) => RefreshCopyRows();

    private void BtnCopyRedo_Click(object sender, RoutedEventArgs e)
    {
        var record = _selectedCopyId.HasValue ? _host.Copies.FirstOrDefault(r => r.Id == _selectedCopyId.Value) : null;
        if (record != null) _host.OpenCopyFromRecord(record);
    }

    private void BtnCopyForget_Click(object sender, RoutedEventArgs e)
    {
        var record = _selectedCopyId.HasValue ? _host.Copies.FirstOrDefault(r => r.Id == _selectedCopyId.Value) : null;
        if (record == null) return;
        var ok = ConfirmDialog.Show(_host, "忘记复制记录？", "将移除记录，不删除目标文件和已存在的文件。", null, "忘记记录");
        if (!ok) return;
        _selectedCopyId = null;
        _host.ForgetCopy(record.Id);
    }
}
