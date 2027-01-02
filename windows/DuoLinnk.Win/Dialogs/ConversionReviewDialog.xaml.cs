using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public partial class ConversionReviewDialog : Window
{
    private readonly MainWindow _host;
    private Job _job;

    private sealed class Row
    {
        public Entry Entry = null!;
        public string State = "";
        public string? Backup;
        public string? Temp;
    }

    public ConversionReviewDialog(MainWindow host, Job job)
    {
        InitializeComponent();
        _host = host;
        _job = job;
        Loaded += (_, _) => LoadRows();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void LoadRows()
    {
        var snapshot = _job;
        Task.Run(() =>
        {
            var engine = new LinkEngine();
            return snapshot.ConversionRecords.Select(row =>
            {
                var state = engine.ConversionState(row, snapshot);
                var backup = state is "目标缺失，可恢复原件" or "转换完成，备份已保留" ? row.LinkBackup : null;
                var temp = engine.TemporaryLink(row, snapshot);
                return new Row { Entry = row, State = state, Backup = backup, Temp = temp };
            }).ToList();
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            LoadingText.Visibility = Visibility.Collapsed;
            Render(t.Result);
        }));
    }

    private void Render(List<Row> rows)
    {
        RowsPanel.Children.Clear();
        var good = Ui.Brush("GoodBrush");
        var attention = Ui.Brush("AttentionBrush");
        var secondary = Ui.Brush("TextSecondaryBrush");
        var iconFont = (FontFamily)FindResource("IconFont");
        foreach (var item in rows)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            var path = new TextBlock { Text = item.Entry.Dst, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Entry.Dst };
            stack.Children.Add(path);

            var line = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ok = item.State is "转换完成，备份已保留" or "原件仍在目标位置" or "原件已恢复";
            line.Children.Add(new TextBlock { Text = item.State, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ok ? good : attention, VerticalAlignment = VerticalAlignment.Center });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (item.Backup != null)
            {
                var backupPath = item.Backup;
                var btn = new Button { Content = "原文件备份", Style = (Style)FindResource("LinkButton") };
                btn.Click += (_, _) => Ui.Reveal(backupPath);
                actions.Children.Add(btn);
            }
            if (item.State == "目标缺失，可恢复原件")
            {
                var btn = new Button { Content = "恢复原件", Style = (Style)FindResource("LinkButton") };
                var row = item.Entry;
                btn.Click += (_, _) => Restore(row);
                actions.Children.Add(btn);
            }
            Grid.SetColumn(actions, 1);
            line.Children.Add(actions);
            stack.Children.Add(line);

            if (item.Temp != null)
            {
                var temp = item.Temp;
                var stage = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                stage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                stage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                stage.Children.Add(new TextBlock { Text = "\uE71B", FontFamily = iconFont, FontSize = 12, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                var name = new TextBlock { Text = Fs.Leaf(temp), FontSize = 12, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = temp };
                Grid.SetColumn(name, 1);
                stage.Children.Add(name);
                var locate = new Button { Content = "定位临时链接", Style = (Style)FindResource("LinkButton"), FontSize = 12 };
                locate.Click += (_, _) => Ui.Reveal(temp);
                Grid.SetColumn(locate, 2);
                stage.Children.Add(locate);
                stack.Children.Add(stage);
            }
            RowsPanel.Children.Add(stack);
            RowsPanel.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("DividerBrush"), Margin = new Thickness(0, 6, 0, 0) });
        }
        if (rows.Count == 0)
            RowsPanel.Children.Add(new TextBlock { Text = "没有转换记录", Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 20) });
    }

    private void Restore(Entry row)
    {
        var ok = ConfirmDialog.Show(this, "恢复原件", "将备份移回原位置，不覆盖现有文件。\n" + row.Dst, null, "恢复原件");
        if (!ok) return;
        var job = _job;
        var persist = !_host.IsTemporaryJob(job.Id);
        _host.RunTask("正在恢复原件…", (token, report) =>
        {
            token.ThrowIfCancellationRequested();
            var engine = new LinkEngine(report);
            engine.RestoreOriginal(row, job);
            token.ThrowIfCancellationRequested();
            return engine.RecordRestore(row, job);
        }, (updated, cancelled) =>
        {
            if (updated == null) return;
            _job = updated;
            _host.ReplaceJob(updated, persist);
            _host.Error("已恢复原件，请重新核验");
            LoadRows();
        });
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
