using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public partial class ScanReportDialog : Window
{
    private readonly Action<int> _pick;

    public ScanReportDialog(Window owner, ScanReport report, bool partial, DateTime time, string scopeText, Action<int> pick)
    {
        InitializeComponent();
        Owner = owner;
        _pick = pick;
        var stats = report.Stats;
        StatTotal.Text = stats.Total.ToString("N0");
        StatMulti.Text = stats.Multi.ToString("N0");
        StatSingle.Text = stats.Single.ToString("N0");
        StatIncomplete.Text = stats.Incomplete.ToString("N0");
        PartialText.Visibility = partial ? Visibility.Visible : Visibility.Collapsed;
        TimeText.Text = Fmt.Time(time);
        ScopeText.Text = scopeText;
        ScopeText.ToolTip = scopeText;

        var secondary = (Brush)FindResource("TextSecondaryBrush");
        var primary = (Brush)FindResource("TextPrimaryBrush");
        void Metric(string label, string value, bool attention = false)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center });
            var val = new TextBlock
            {
                Text = value, FontSize = 13, Foreground = attention ? Ui.Brush("AttentionBrush") : primary,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = (FontFamily)FindResource("UiFont")
            };
            Grid.SetColumn(val, 1);
            row.Children.Add(val);
            MetricPanel.Children.Add(row);
        }
        Metric("遍历目录", report.Folders.ToString("N0"));
        Metric("检查条目", report.Examined.ToString("N0"));
        Metric("已确认路径", stats.Paths.ToString("N0"));
        Metric("尚未定位的路径", stats.Missing.ToString("N0"), stats.Missing > 0);
        Metric("警告", stats.Warnings.ToString("N0"), stats.Warnings > 0);
        Metric("去重后逻辑大小", Fmt.Bytes(stats.Bytes));
        Metric("扫描耗时", $"{report.Seconds:0.000} s");
        BtnIncomplete.IsEnabled = stats.Incomplete > 0;
        BtnWarnings.IsEnabled = stats.Warnings > 0;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void BtnIncomplete_Click(object sender, RoutedEventArgs e) { _pick(3); Close(); }

    private void BtnWarnings_Click(object sender, RoutedEventArgs e) { _pick(4); Close(); }

    private void BtnDone_Click(object sender, RoutedEventArgs e) => Close();
}
