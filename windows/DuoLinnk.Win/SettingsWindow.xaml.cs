using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;
using Microsoft.Win32;

namespace DuoLinnk;

public partial class SettingsWindow : Window
{
    private readonly MainWindow _host;
    private readonly Prefs _prefs;
    private int _tab;
    private string? _storagePath;

    private static readonly string[] TabNames = { "通用", "硬链接", "查询", "历史", "存储兼容性", "关于" };
    private static readonly int[] StartOrder = { 1, 3, 0, 2 };
    private static readonly int[] DaysOptions = { 0, 30, 90, 365 };

    public SettingsWindow(MainWindow host)
    {
        _host = host;
        _prefs = host.Prefs;
        InitializeComponent();

        var version = typeof(SettingsWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);
        var versionText = $"v{version.Major}.{version.Minor}.{version.Build}";
        SideVersion.Text = versionText;
        TxtAboutVersion.Text = "Windows · " + versionText + " · .NET 8 WPF";
        TxtStoragePath.Text = "尚未选择文件夹";

        StartSegment.SetItems("硬链接", "复制", "查询", "历史");
        StartSegment.SelectionChanged += i => { _prefs.Start = StartOrder[i]; _prefs.Save(); };

        ConflictSegment.SetItems("跳过冲突项，继续创建", "停止整批创建");
        ConflictSegment.SelectionChanged += i => { _prefs.StopOnConflict = i == 1; _prefs.Save(); };

        DaysSegment.SetItems("永久", "30 天", "90 天", "一年");
        DaysSegment.SelectionChanged += i => { _prefs.Days = DaysOptions[i]; _prefs.Save(); RefreshHistoryPanel(); };

        var startIndex = Array.IndexOf(StartOrder, _prefs.Start);
        StartSegment.Select(startIndex >= 0 ? startIndex : 0);
        ShowTab(0);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.OriginalSource is not Button)
        {
            try { DragMove(); } catch { /* 忽略 */ }
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        e.Handled = true;
        Close();
    }

    // ───────────────────────────── 分类切换 ─────────────────────────────

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && int.TryParse(tag, out var index)) ShowTab(index);
    }

    private void ShowTab(int index)
    {
        _tab = index;
        TabTitle.Text = TabNames[index];
        var panels = new[] { PanelGeneral, PanelLink, PanelQuery, PanelHistory, PanelStorage, PanelAbout };
        for (var i = 0; i < panels.Length; i++) panels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        var tabs = new[] { (TabGeneral, IconGeneral), (TabLink, IconLink), (TabQuery, IconQuery), (TabHistory, IconHistory), (TabStorage, IconStorage), (TabAbout, IconAbout) };
        var accent = Ui.Brush("AccentBrush");
        var primary = Ui.Brush("TextPrimaryBrush");
        for (var i = 0; i < tabs.Length; i++)
        {
            var (button, icon) = tabs[i];
            var on = i == index;
            button.Background = on ? Ui.Brush("AccentSoftBrush") : Brushes.Transparent;
            button.Foreground = primary;
            button.FontWeight = on ? FontWeights.Medium : FontWeights.Normal;
            icon.Foreground = on ? accent : Ui.Brush("TextSecondaryBrush");
        }

        switch (index)
        {
            case 0: StartSegment.Select(Math.Max(0, Array.IndexOf(StartOrder, _prefs.Start))); break;
            case 1: RefreshLinkPanel(); break;
            case 2: RefreshQueryPanel(); break;
            case 3: RefreshHistoryPanel(); break;
            case 5: break;
        }
    }

    // ───────────────────────────── 硬链接 ─────────────────────────────

    private void RefreshLinkPanel()
    {
        var dest = _prefs.Destination;
        TxtDefaultDest.Text = string.IsNullOrWhiteSpace(dest) ? "未设置" : dest;
        TxtDefaultDest.ToolTip = dest;
        ChkSkipHidden.IsChecked = _prefs.SkipHidden;
        ConflictSegment.Select(_prefs.StopOnConflict ? 1 : 0);
    }

    private void BtnDefaultDestClear_Click(object sender, RoutedEventArgs e)
    {
        _prefs.Destination = "";
        _prefs.Save();
        RefreshLinkPanel();
    }

    private void BtnDefaultDestPick_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择默认目标目录" };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;
        _prefs.Destination = Fs.Norm(dialog.FolderName);
        _prefs.Save();
        RefreshLinkPanel();
    }

    private void LinkPref_Changed(object sender, RoutedEventArgs e)
    {
        _prefs.SkipHidden = ChkSkipHidden.IsChecked == true;
        _prefs.Save();
    }

    // ───────────────────────────── 查询 ─────────────────────────────

    private void RefreshQueryPanel()
    {
        var folder = _prefs.ScanFolder;
        TxtScanFolder.Text = string.IsNullOrWhiteSpace(folder) ? "未设置" : folder;
        TxtScanFolder.ToolTip = folder;
        ChkRecursive.IsChecked = _prefs.Recursive;
        ChkHistoryPaths.IsChecked = _prefs.HistoryPaths;
        BuildFolderList();
    }

    private void BuildFolderList()
    {
        FolderList.Children.Clear();
        if (_prefs.Folders.Count == 0)
        {
            FolderList.Children.Add(new TextBlock { Text = "尚未添加常用目录", Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 4, 0, 4) });
            return;
        }
        foreach (var path in _prefs.Folders.ToList())
        {
            var row = new Grid { Height = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new TextBlock
            {
                Text = path, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path
            };
            var remove = new Button { Content = "移除", Style = (Style)FindResource("PillButton"), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            var captured = path;
            remove.Click += (_, _) => { _prefs.Folders.Remove(captured); _prefs.Save(); RefreshQueryPanel(); };
            Grid.SetColumn(remove, 1);
            row.Children.Add(text);
            row.Children.Add(remove);
            FolderList.Children.Add(row);
        }
    }

    private void BtnScanFolderClear_Click(object sender, RoutedEventArgs e)
    {
        _prefs.ScanFolder = "";
        _prefs.Save();
        RefreshQueryPanel();
    }

    private void BtnScanFolderPick_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择默认扫描目录" };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;
        _prefs.ScanFolder = Fs.Norm(dialog.FolderName);
        _prefs.Save();
        RefreshQueryPanel();
    }

    private void QueryPref_Changed(object sender, RoutedEventArgs e)
    {
        _prefs.Recursive = ChkRecursive.IsChecked == true;
        _prefs.HistoryPaths = ChkHistoryPaths.IsChecked == true;
        _prefs.Save();
    }

    private void BtnAddScope_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "添加常用扫描范围", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var raw in dialog.FolderNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var path = Fs.Norm(raw);
            if (_prefs.Folders.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) continue;
            _prefs.Folders.Add(path);
        }
        _prefs.Save();
        RefreshQueryPanel();
    }

    // ───────────────────────────── 历史 ─────────────────────────────

    private void RefreshHistoryPanel()
    {
        ChkRecord.IsChecked = _prefs.Record;
        var index = Array.IndexOf(DaysOptions, _prefs.Days);
        DaysSegment.Select(index >= 0 ? index : 0);
        var persisted = _host.Jobs.Where(j => !_host.IsTemporaryJob(j.Id)).ToList();
        var expired = _prefs.Expired(persisted);
        TxtHistoryStat.Text = $"已保存 {persisted.Count} 项 · 到期 {expired.Count} 项";
        BtnExpired.IsEnabled = expired.Count > 0;
    }

    private void HistoryPref_Changed(object sender, RoutedEventArgs e)
    {
        _prefs.Record = ChkRecord.IsChecked == true;
        _prefs.Save();
    }

    private void BtnExpired_Click(object sender, RoutedEventArgs e)
    {
        var persisted = _host.Jobs.Where(j => !_host.IsTemporaryJob(j.Id)).ToList();
        var expired = _prefs.Expired(persisted);
        if (expired.Count == 0) return;
        var lines = expired.Select(j => $"{j.Name} · {Fmt.Time(j.Date)} → {j.Dest}");
        var ok = ConfirmDialog.Show(this, "移除到期记录", "只移除下列历史记录，不删除文件或硬链接。此操作无法撤销。", lines, "确认移除");
        if (!ok) return;
        foreach (var job in expired) _host.ForgetJob(job.Id);
        RefreshHistoryPanel();
    }

    // ───────────────────────────── 存储兼容性 ─────────────────────────────

    private void BtnStoragePick_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择要检查的文件夹" };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;
        Inspect(dialog.FolderName);
    }

    private void Inspect(string folder)
    {
        _storagePath = folder;
        TxtStoragePath.Text = folder;
        TxtStoragePath.ToolTip = folder;
        StorageGrid.Visibility = Visibility.Visible;
        TxtStorageOutcome.Visibility = Visibility.Collapsed;
        TxtStorageSample.Visibility = Visibility.Collapsed;

        var kind = "未知";
        try
        {
            if (Fs.IsNetwork(folder)) kind = "网络位置";
            else
            {
                var root = Fs.VolumeRoot(folder);
                if (root != null)
                {
                    kind = new DriveInfo(root).DriveType switch
                    {
                        DriveType.Fixed => "本地磁盘",
                        DriveType.Removable => "可移动磁盘",
                        DriveType.CDRom => "光盘驱动器",
                        DriveType.Network => "网络位置",
                        _ => "未知"
                    };
                }
            }
        }
        catch { /* 保持未知 */ }

        var format = Fs.Format(folder);
        var writable = Fs.Writable(folder);
        var supports = format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || format.Equals("ReFS", StringComparison.OrdinalIgnoreCase);
        TxtKind.Text = kind;
        TxtFormat.Text = format;
        TxtWritable.Text = writable ? "是" : "否";
        TxtHardLinks.Text = supports ? "是" : "否";
        BtnStorageTest.IsEnabled = writable;
    }

    private void BtnStorageTest_Click(object sender, RoutedEventArgs e)
    {
        if (_storagePath == null) return;
        var folder = Path.Combine(_storagePath, "DuoLinnk-Test-" + Guid.NewGuid().ToString("N"));
        var ok = ConfirmDialog.Show(this, "确认创建测试样本？", "将新建以下目录，保留一个空文件及其硬链接。样本可能同步至远端。\n\n" + folder, null, "创建样本");
        if (!ok) return;
        TxtStorageSample.Text = folder;
        TxtStorageSample.Visibility = Visibility.Visible;
        try
        {
            Directory.CreateDirectory(folder);
            var first = Path.Combine(folder, "a.bin");
            var second = Path.Combine(folder, "b.bin");
            using (var stream = new FileStream(first, FileMode.CreateNew, FileAccess.Write)) stream.WriteByte(0x5A);
            if (!Fs.CreateHardLink(second, first, out var code)) throw new Failure("无法创建硬链接 · " + Fs.ErrorText(code));
            var fa = Fs.FactOf(first);
            var fb = Fs.FactOf(second);
            if (fa == null || fb == null || !fa.ConfirmedLink(fb) || fa.Count != 2) throw new Failure("硬链接关系核验失败");
            TxtStorageOutcome.Text = "本机通过 · 文件身份相同，链接数为 2";
            TxtStorageOutcome.Foreground = Ui.Brush("GoodBrush");
        }
        catch (Exception ex)
        {
            TxtStorageOutcome.Text = ex.Message;
            TxtStorageOutcome.Foreground = Ui.Brush("AttentionBrush");
        }
        TxtStorageOutcome.Visibility = Visibility.Visible;
    }

    // ───────────────────────────── 关于 ─────────────────────────────

    private void BtnOpenRepo_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/7s8x/DuoLinnk");

    private void BtnOpenPrivacy_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/7s8x/DuoLinnk/blob/main/PRIVACY.md");

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* 忽略打开失败 */ }
    }
}
