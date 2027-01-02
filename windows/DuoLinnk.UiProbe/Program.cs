using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DuoLinnk;
using DuoLinnk.Core;
using DuoLinnk.Dialogs;

namespace DuoLinnk.UiProbe;

public static class Program
{
    private static readonly List<string> Failures = new();
    private static string _outDir = "";

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        _outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "duolinnk-shots");
        Directory.CreateDirectory(_outDir);
        var keep = args.Contains("--keep");
        var root = Path.Combine(Path.GetTempPath(), "duolinnk-probe-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            // 数据隔离：探针全程使用独立数据目录，绝不读写真实用户设置与历史。
            Environment.SetEnvironmentVariable("DUOLINNK_DATA_DIR", Path.Combine(root, "data"));
            BuildFixture(root);
            PreparePrefs(Path.Combine(root, "links"));

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/DuoLinnk;component/Themes/Mac.xaml", UriKind.Absolute)
            });
            app.DispatcherUnhandledException += (_, e) =>
            {
                Failures.Add(e.Exception.ToString());
                Console.Error.WriteLine("[UNHANDLED] " + e.Exception);
                e.Handled = true;
            };

            var window = new MainWindow { Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show();
            Pump(500);

            // 01 硬链接草稿（空）
            Shot(window, "01-link-empty.png");

            // 02 硬链接预览
            window.LinkView.AddExternal(new[] { new SourceRef { Url = Path.Combine(root, "资料") } });
            WaitUntil(() => Text(window.LinkView, "StatTotal") == "4", 4000, "硬链接预检未完成");
            Pump(200);
            Shot(window, "02-link-preview.png");

            // 03 硬链接创建 + 进行中/结果
            Click(window.LinkView, "BtnCreateLinks");
            WaitUntil(() => window.LinkView.ShowingTransfers, 3000, "未进入进行中视图");
            WaitUntil(() => !window.LinkView.HasActive && window.Jobs.Count > 0, 8000, "硬链接创建未完成");
            Pump(400);
            Shot(window, "03-link-transfers.png");
            Console.WriteLine($"jobs={window.Jobs.Count} status={window.Jobs.FirstOrDefault()?.Status} summary={window.Jobs.FirstOrDefault()?.Summary}");

            // 04 查询空状态
            Click(window, "NavQuery");
            Pump(250);
            Shot(window, "04-query-empty.png");

            // 05 查询结果
            window.QueryView.ScanPaths(new[] { Path.Combine(root, "资料") });
            WaitUntil(() => !window.Busy && Text(window.QueryView, "StatTotal") != "0", 8000, "查询未完成");
            Pump(300);
            Shot(window, "05-query-results.png");
            Console.WriteLine($"query total={Text(window.QueryView, "StatTotal")} multi={Text(window.QueryView, "StatMulti")} single={Text(window.QueryView, "StatSingle")} incomplete={Text(window.QueryView, "StatIncomplete")}");

            // 06 双文件比对
            window.SetQueryCompare(true);
            window.QueryView.SetCompare(true);
            var compareA = Path.Combine(root, "资料", "文档A.txt");
            var compareB = Path.Combine(root, "links", "资料", "文档A.txt");
            DropOn(window.QueryView, "CompareA", compareA);
            Pump(120);
            DropOn(window.QueryView, "CompareB", compareB);
            Pump(250);
            Shot(window, "06-query-compare.png");
            Console.WriteLine("compare=" + Text(window.QueryView, "CompareStatus"));
            window.SetQueryCompare(false);
            window.QueryView.SetCompare(false);

            // 07 历史（硬链接）
            Click(window, "NavHistory");
            Pump(300);
            Shot(window, "07-history.png");

            // 08 核验
            Click(window.HistoryView, "BtnVerify");
            WaitUntil(() => !window.Busy, 8000, "核验未完成");
            Pump(300);
            Shot(window, "08-history-verified.png");
            Console.WriteLine($"verified={window.Jobs.FirstOrDefault()?.Summary}");

            // 09 复制草稿 + 预览
            Click(window, "NavCopy");
            Pump(250);
            Shot(window, "09-copy-empty.png");
            window.CopyView.AddSources(new[] { Path.Combine(root, "其他") });
            WaitUntil(() => Text(window.CopyView, "StatCount") == "1", 5000, "复制预检未完成");
            Pump(200);
            Shot(window, "10-copy-preview.png");

            // 11 复制执行 + 结果
            Click(window.CopyView, "BtnStartCopy");
            WaitUntil(() => window.CopyView.ShowingTransfers, 3000, "未进入复制进行中视图");
            WaitUntil(() => !window.CopyView.HasActive, 15000, "复制未完成");
            Pump(400);
            Shot(window, "11-copy-transfers.png");
            Console.WriteLine("copies=" + window.Copies.Count + " status=" + window.Copies.FirstOrDefault()?.Status + " files=" + window.Copies.FirstOrDefault()?.Files);

            // 12 复制历史
            window.OpenCopyHistory();
            Pump(300);
            Shot(window, "12-copy-history.png");

            // 13 设置窗口
            var settings = new SettingsWindow(window) { Owner = window };
            settings.Show();
            Pump(300);
            Shot(settings, "13-settings-general.png");
            Click(settings, "TabLink");
            Pump(150);
            Shot(settings, "14-settings-link.png");
            Click(settings, "TabQuery");
            Pump(150);
            Shot(settings, "15-settings-query.png");
            Click(settings, "TabHistory");
            Pump(150);
            Shot(settings, "16-settings-history.png");
            Click(settings, "TabStorage");
            Pump(150);
            Shot(settings, "17-settings-storage.png");
            Click(settings, "TabAbout");
            Pump(150);
            Shot(settings, "18-settings-about.png");
            Click(settings, "BtnCloseSettings");
            WaitUntil(() => !settings.IsVisible, 2000, "设置窗口未通过关闭按钮关闭");

            // ── 19 复制冲突：修改源文件后再次预检 → 处理冲突 → 备份并替换 ──
            var sourceX = Path.Combine(root, "其他", "X.txt");
            File.WriteAllText(sourceX, new string('y', 5000), Encoding.UTF8);
            Click(window, "NavCopy");
            window.CopyView.SetShowing(false);
            window.CopyView.AddSources(new[] { Path.Combine(root, "其他") });
            WaitUntil(() => Vis(window.CopyView, "BtnHandleCopyConflicts") == Visibility.Visible, 5000, "复制冲突预检未完成");
            Pump(200);
            Shot(window, "19-copy-conflict.png");
            Console.WriteLine($"conflict skipped={Text(window.CopyView, "StatSkipped")}");

            WhenDialog<CopyAllItemsDialog>(d =>
            {
                Shot(d, "20-copy-all-items.png");
                ClickText(d, "全选可替换项");
                Pump(120);
                Shot(d, "21-copy-all-items-selected.png");
                Console.WriteLine("copy-items=" + Text(d, "SummaryText"));
                ClickText(d, "好");
            });
            Click(window.CopyView, "BtnHandleCopyConflicts");
            WaitUntil(() => Text(window.CopyView, "ReplaceNotice").Contains("将备份并替换"), 3000, "替换提示未更新");
            Pump(150);
            Shot(window, "22-copy-replace-notice.png");

            WhenDialog<ConfirmDialog>(d =>
            {
                Shot(d, "23-confirm-replace.png");
                Click(d, "ConfirmButton");
            });
            Click(window.CopyView, "BtnStartCopy");
            WaitUntil(() => window.CopyView.ShowingTransfers, 3000, "未进入复制进行中视图");
            WaitUntil(() => !window.CopyView.HasActive && window.Copies.Count >= 2, 20000, "替换复制未完成");
            Pump(400);
            Shot(window, "24-copy-replaced.png");
            var destFolder = Path.Combine(root, "links", "其他");
            var replaced = File.ReadAllText(Path.Combine(destFolder, "X.txt"));
            var backups = Directory.GetFiles(destFolder, "DuoLinnk-*.backup");
            Console.WriteLine($"replace status={window.Copies.FirstOrDefault()?.Status} len={replaced.Length} backups={backups.Length}");
            if (replaced.Length != 5000) Failures.Add("替换后目标文件不是新内容");
            if (backups.Length != 1) Failures.Add("替换后未生成备份文件");

            // ── 25 高级选项对话框 ──
            var extraSource = Path.Combine(root, "补充");
            Directory.CreateDirectory(extraSource);
            File.WriteAllText(Path.Combine(extraSource, "Z.txt"), "zzzz", Encoding.UTF8);
            window.CopyView.SetShowing(false);
            window.CopyView.AddSources(new[] { extraSource });
            WaitUntil(() => Text(window.CopyView, "PreviewTitle").Contains("补充"), 5000, "补充来源预检未完成");
            Pump(150);
            WhenDialog<CopyAdvancedDialog>(d =>
            {
                Shot(d, "25-copy-advanced.png");
                Toggle(d, "ChkStrict");
                Toggle(d, "ChkResume");
                Pump(150);
                Shot(d, "26-copy-advanced-custom.png");
                Console.WriteLine("advanced write=" + Text(d, "WriteText") + " command=" + Text(d, "CommandText"));
                ClickText(d, "好");
            });
            Click(window.CopyView, "BtnAdvanced");
            WaitUntil(() => Text(window.CopyView, "ModeText").StartsWith("自定义复制"), 4000, "高级选项未生效");
            WaitUntil(() => Text(window.CopyView, "StatCount") == "1", 5000, "自定义选项预检未完成");
            Pump(250);
            Shot(window, "27-copy-custom-mode.png");
            Console.WriteLine("mode=" + Text(window.CopyView, "ModeText"));

            // ── 28 目标缺失 → 核验 → 补链预览 → 补建 ──
            var missingTarget = Path.Combine(root, "links", "资料", "隐藏.txt");
            File.Delete(missingTarget);
            window.OpenLinkHistory();
            Pump(250);
            Click(window.HistoryView, "BtnVerify");
            WaitUntil(() => !window.Busy, 8000, "重新核验未完成");
            Pump(350);
            Shot(window, "28-history-missing.png");
            var missingJob = window.Jobs.First();
            Console.WriteLine($"missing problems={missingJob.Problems} candidates={missingJob.Candidates.Count} summary={missingJob.Summary} repairEnabled={(window.HistoryView.FindName("BtnRepair") as ButtonBase)?.IsEnabled}");

            WhenDialog<AlertDialog>(d =>
            {
                Shot(d, "31-repair-alert.png");
                Click(d, "OkButton");
            }, 20000);
            WhenDialog<RepairSheetDialog>(d =>
            {
                Shot(d, "29-repair-sheet.png");
                ClickText(d, "仅目标缺失");
                Pump(120);
                Shot(d, "30-repair-sheet-selected.png");
                Console.WriteLine("repair count=" + Text(d, "CountText"));
                Click(d, "BtnConfirm");
            });
            Click(window.HistoryView, "BtnRepair");
            WaitUntil(() => !window.Busy, 10000, "补建未完成");
            Pump(500);
            Shot(window, "32-history-repaired.png");
            Console.WriteLine($"repaired exists={File.Exists(missingTarget)} problems={window.Jobs.First().Problems} summary={window.Jobs.First().Summary}");
            if (!File.Exists(missingTarget)) Failures.Add("补链后目标文件未恢复");
            if (window.Jobs.First().Problems != 0) Failures.Add("补链后仍有待处理项");

            // ── 33 查询：扫描报告 & 扩大查询范围 ──
            Click(window, "NavQuery");
            Pump(300);
            WhenDialog<ScanReportDialog>(d =>
            {
                Shot(d, "33-scan-report.png");
                ClickText(d, "完成");
            });
            Click(window.QueryView, "BtnReport");
            Pump(200);
            WhenDialog<ScopeEditorDialog>(d =>
            {
                Shot(d, "34-scope-editor.png");
                ClickText(d, "取消");
            });
            Click(window.QueryView, "BtnScope");
            Pump(200);

            // ── 35 硬链接冲突对话框（同名同内容，可备份后转换） ──
            var dupSrc = Path.Combine(root, "重复源");
            var dupDest = Path.Combine(root, "links", "重复源");
            Directory.CreateDirectory(dupSrc);
            Directory.CreateDirectory(dupDest);
            File.WriteAllText(Path.Combine(dupSrc, "dup.txt"), "same content", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dupDest, "dup.txt"), "same content", Encoding.UTF8);
            var conflictPlan = new LinkEngine().Plan(new List<SourceRef> { new SourceRef { Url = dupSrc } }, Path.Combine(root, "links"), false, false);
            Console.WriteLine($"conflict plan entries={conflictPlan.Entries.Count} conflicts={conflictPlan.Entries.Count(e => e.Conflict)}");
            var conflictsDialog = new LinkConflictsDialog(window, conflictPlan, new Dictionary<string, LinkComparison>(), _ => { }) { Owner = window };
            conflictsDialog.Show();
            WaitUntil(() => Text(conflictsDialog, "CompareState").Length > 0 && Text(conflictsDialog, "CompareState") != "正在比对…", 5000, "冲突比对未完成");
            Pump(200);
            Shot(conflictsDialog, "35-link-conflicts.png");
            Console.WriteLine("conflict compare=" + Text(conflictsDialog, "CompareState"));
            conflictsDialog.Close();

            // ── 36 转换记录检查（空状态） ──
            var review = new ConversionReviewDialog(window, new Job { Dest = Path.Combine(root, "links") }) { Owner = window };
            review.Show();
            Pump(600);
            Shot(review, "36-conversion-review.png");
            review.Close();

            // ── 37 Windows 标题栏按钮（右上角最小化 / 最大化·还原 / 关闭） ──
            window.Navigate(1);
            Pump(250);
            Shot(window, "37-window-caption.png");
            var maxButton = window.FindName("BtnMaximize") as Button ?? throw new InvalidOperationException("找不到 BtnMaximize");
            Console.WriteLine($"caption buttons={(window.FindName("BtnMinimize") as Button != null)},{(window.FindName("BtnClose") as Button != null)} glyph={Glyph(maxButton.Content)} tip={maxButton.ToolTip}");
            Click(window, "BtnMaximize");
            WaitUntil(() => window.WindowState == WindowState.Maximized, 3000, "窗口未最大化");
            Pump(250);
            Console.WriteLine($"maximized glyph={Glyph(maxButton.Content)} tip={maxButton.ToolTip}");
            if (Glyph(maxButton.Content) != "E923") Failures.Add("最大化按钮未切换为还原图标");
            if ((maxButton.ToolTip as string) != "向下还原") Failures.Add("最大化按钮提示未切换为向下还原");
            Shot(window, "38-window-maximized.png");
            Click(window, "BtnMaximize");
            WaitUntil(() => window.WindowState == WindowState.Normal, 3000, "窗口未还原");
            Pump(150);
            Console.WriteLine($"restored glyph={Glyph(maxButton.Content)} tip={maxButton.ToolTip}");
            if (Glyph(maxButton.Content) != "E922") Failures.Add("还原按钮未切回最大化图标");

            // ── 39 暂停复制：robocopy 被挂起，界面显示已暂停 ──
            var robocopyBaseline = Process.GetProcessesByName("robocopy").Length;
            var copiesBeforeExit = window.Copies.Count;
            Click(window, "NavCopy");
            window.CopyView.SetShowing(false);
            // 清掉第 25 步遗留在草稿里的「补充」来源，避免与新来源合并预检。
            Click(window.CopyView, "BtnSourceRemove");
            window.CopyView.AddSources(new[] { Path.Combine(root, "大文件") });
            var previewClock = Stopwatch.StartNew();
            WaitUntil(() => Text(window.CopyView, "StatCount").Replace(",", "") == "1200" || Text(window.CopyView, "ProblemText").Length > 0,
                60000, "大目录复制预检未完成(1200)");
            Console.WriteLine($"preview elapsed={previewClock.ElapsedMilliseconds}ms problem={Text(window.CopyView, "ProblemText")}");
            Click(window.CopyView, "BtnStartCopy");
            WaitUntil(() => window.CopyView.ShowingTransfers, 3000, "未进入复制进行中视图");
            Pump(400);
            Click(window.CopyView, "BtnPauseCopy");
            Pump(400);
            Console.WriteLine("pause title=" + Text(window.CopyView, "ActiveTitle") + " file=" + Text(window.CopyView, "ActiveFile"));
            if (Text(window.CopyView, "ActiveTitle") != "已暂停") Failures.Add("暂停后未显示已暂停");
            Shot(window, "39-copy-paused.png");

            // ── 40 暂停时加入复制队列；退出确认先取消，窗口保持打开 ──
            window.CopyView.SetShowing(false);
            window.CopyView.AddSources(new[] { Path.Combine(root, "补充") });
            WaitUntil(() => Text(window.CopyView, "PreviewTitle").Contains("补充"), 5000, "排队任务预检未完成");
            Click(window.CopyView, "BtnStartCopy");
            WaitUntil(() => Text(window.CopyView, "QueueHeader") == "等待中 · 1", 3000, "任务未进入等待队列");
            Pump(150);
            Shot(window, "40-copy-queued.png");

            WhenDialog<ConfirmDialog>(d =>
            {
                Shot(d, "41-exit-confirm.png");
                Click(d, "CancelButton");
            });
            window.Close();
            Pump(300);
            if (!window.IsVisible) Failures.Add("退出确认取消后窗口不应关闭");
            if (!window.CopyView.HasActive) Failures.Add("取消退出后任务不应被取消");

            // ── 41 确认退出：清空等待队列、取消任务、结束 robocopy，然后窗口关闭 ──
            WhenDialog<ConfirmDialog>(d => Click(d, "ConfirmButton"));
            window.Close();
            WaitUntil(() => !window.IsVisible, 20000, "确认退出后窗口未关闭");
            WaitUntil(() => Process.GetProcessesByName("robocopy").Length <= robocopyBaseline, 10000, "robocopy 子进程未结束");
            Pump(300);
            Console.WriteLine($"exit copies={window.Copies.Count} active={window.CopyView.HasActive}");
            if (window.CopyView.HasActive) Failures.Add("退出后仍有进行中的任务");
            // 只允许新增当前任务自己的历史记录；排队任务若被启动会再多一条。
            if (window.Copies.Count > copiesBeforeExit + 1) Failures.Add("等待队列中的任务在退出后被启动了");
            if (File.Exists(Path.Combine(root, "links", "补充", "Z.txt"))) Failures.Add("排队任务在退出后执行了写入");

            window.Close();
            Pump(150);
        }
        catch (Exception ex)
        {
            Failures.Add(ex.ToString());
            Console.Error.WriteLine("[PROBE] " + ex);
        }
        finally
        {
            if (!keep)
            {
                try { Directory.Delete(root, true); } catch { }
            }
            else Console.WriteLine("fixture kept at " + root);
        }

        Console.WriteLine(Failures.Count == 0 ? "PROBE OK" : $"PROBE FAILURES: {Failures.Count}");
        foreach (var failure in Failures.Take(5)) Console.WriteLine(failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    // ───────────────────────────── 夹具 ─────────────────────────────

    private static void BuildFixture(string root)
    {
        var docs = Path.Combine(root, "资料");
        Directory.CreateDirectory(Path.Combine(docs, "子目录"));
        File.WriteAllText(Path.Combine(docs, "文档A.txt"), "hello duolinnk", Encoding.UTF8);
        File.WriteAllText(Path.Combine(docs, "子目录", "B.txt"), new string('b', 2048), Encoding.UTF8);
        File.WriteAllText(Path.Combine(docs, "子目录", "C.txt"), new string('c', 1024), Encoding.UTF8);
        var hidden = Path.Combine(docs, "隐藏.txt");
        File.WriteAllText(hidden, "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Combine(root, "links"));
        var other = Path.Combine(root, "其他");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "X.txt"), new string('x', 4096), Encoding.UTF8);
        var big = Path.Combine(root, "大文件");
        Directory.CreateDirectory(big);
        // 5000 个小文件 → 复制按 200 个一组分块运行，任务持续数秒，便于在界面上暂停。
        for (var i = 0; i < 1200; i++) File.WriteAllText(Path.Combine(big, "f" + i + ".txt"), "x");
    }

    private static void PreparePrefs(string destination)
    {
        var dir = Prefs.Dir;
        Directory.CreateDirectory(dir);
        var prefs = new Prefs { Start = 1, Destination = destination };
        File.WriteAllText(Path.Combine(dir, "settings.json"), System.Text.Json.JsonSerializer.Serialize(prefs, Prefs.JsonOptions));
        File.WriteAllText(Path.Combine(dir, "tasks.json"), "[]");
        File.WriteAllText(Path.Combine(dir, "copies.json"), "[]");
    }

    // ───────────────────────────── 驱动 ─────────────────────────────

    private static void DropOn(FrameworkElement scope, string elementName, params string[] paths)
    {
        var target = scope.FindName(elementName) as UIElement ?? throw new InvalidOperationException("找不到 " + elementName);
        var data = new DataObject(DataFormats.FileDrop, paths);
        var ctor = typeof(DragEventArgs)
            .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .First(c =>
            {
                var p = c.GetParameters();
                return p.Length == 5 && p[0].ParameterType == typeof(IDataObject) && p[3].ParameterType == typeof(DependencyObject);
            });
        var args = (DragEventArgs)ctor.Invoke(new object[] { data, DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(5, 5) });
        args.RoutedEvent = UIElement.DropEvent;
        args.Source = target;
        target.RaiseEvent(args);
        Pump(80);
    }

    private static string Text(FrameworkElement scope, string elementName) => scope.FindName(elementName) switch
    {
        TextBox box => box.Text,
        TextBlock block => block.Text,
        _ => ""
    };

    private static string Glyph(object content) =>
        content is string s && s.Length == 1 ? ((int)s[0]).ToString("X4") : content?.ToString() ?? "";

    private static void Click(FrameworkElement scope, string elementName)
    {
        if (scope.FindName(elementName) is not ButtonBase button) throw new InvalidOperationException("找不到按钮 " + elementName);
        if (!button.IsEnabled) throw new InvalidOperationException("按钮不可用 " + elementName);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        Pump(60);
    }

    private static Visibility Vis(FrameworkElement scope, string elementName) =>
        (scope.FindName(elementName) as FrameworkElement)?.Visibility ?? Visibility.Visible;

    private static void Toggle(FrameworkElement scope, string elementName)
    {
        if (scope.FindName(elementName) is not CheckBox check) throw new InvalidOperationException("找不到开关 " + elementName);
        if (!check.IsEnabled) throw new InvalidOperationException("开关不可用 " + elementName);
        check.IsChecked = !(check.IsChecked ?? false);
        check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, check));
        Pump(60);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void ClickText(DependencyObject scope, string label)
    {
        (scope as FrameworkElement)?.UpdateLayout();
        var button = Descendants<ButtonBase>(scope).FirstOrDefault(b => b.IsVisible && (b.Content as string) == label)
            ?? throw new InvalidOperationException("找不到按钮文案 " + label);
        if (!button.IsEnabled) throw new InvalidOperationException("按钮不可用 " + label);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        Pump(60);
    }

    /// <summary>在模态对话框出现后由计时器接管：截图、操作并关闭它。</summary>
    private static void WhenDialog<T>(Action<T> handle, int timeoutMs = 8000) where T : Window
    {
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => { }, Dispatcher.CurrentDispatcher);
        timer.Tick += (_, _) =>
        {
            if (clock.ElapsedMilliseconds > timeoutMs)
            {
                timer.Stop();
                Failures.Add("等待对话框超时：" + typeof(T).Name);
                return;
            }
            var dialog = Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible);
            if (dialog == null) return;
            timer.Stop();
            try
            {
                dialog.UpdateLayout();
                handle(dialog);
            }
            catch (Exception ex)
            {
                Failures.Add("对话框处理失败 " + typeof(T).Name + ": " + ex);
                try { dialog.Close(); } catch { }
            }
        };
        timer.Start();
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs, string message)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return;
            Pump(60);
        }
        throw new TimeoutException(message);
    }

    private static void Shot(Window window, string name)
    {
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        var width = (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) throw new InvalidOperationException("窗口尺寸为 0");
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(_outDir, name));
        encoder.Save(stream);
        Console.WriteLine($"shot {name} {width}x{height}");
    }
}
