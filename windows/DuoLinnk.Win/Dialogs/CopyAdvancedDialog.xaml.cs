using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public partial class CopyAdvancedDialog : Window
{
    private readonly List<SourceRef> _sources;
    private readonly string? _dest;
    private CopyOptions _options;
    private bool _loading;

    public CopyOptions Result { get; private set; }

    public CopyAdvancedDialog(Window owner, List<SourceRef> sources, string? dest, CopyOptions options)
    {
        InitializeComponent();
        Owner = owner;
        _sources = sources;
        _dest = dest;
        _options = options.Clone();
        Result = options.Clone();
        _loading = true;
        ChkIncremental.IsChecked = _options.Incremental;
        ChkStrict.IsChecked = _options.Strict;
        ChkPreserve.IsChecked = _options.Preserve;
        ChkSkipHidden.IsChecked = _options.SkipHidden;
        ChkResume.IsChecked = _options.Resume;
        ChkRetry.IsChecked = _options.Retry;
        TxtRetries.Text = _options.Retries.ToString();
        TxtWait.Text = _options.WaitSeconds.ToString();
        TxtThreads.Text = _options.Threads.ToString();
        _loading = false;
        RefreshPreview();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ReadBack();
        RefreshPreview();
    }

    private void Numeric_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ReadBack();
        RefreshPreview();
    }

    private void ReadBack()
    {
        _options.Incremental = ChkIncremental.IsChecked == true;
        _options.Strict = ChkStrict.IsChecked == true;
        _options.Preserve = ChkPreserve.IsChecked == true;
        _options.SkipHidden = ChkSkipHidden.IsChecked == true;
        _options.Resume = ChkResume.IsChecked == true;
        _options.Retry = ChkRetry.IsChecked == true;
        _options.Retries = ParseInt(TxtRetries.Text, _options.Retries, 0, 20);
        _options.WaitSeconds = ParseInt(TxtWait.Text, _options.WaitSeconds, 0, 60);
        _options.Threads = ParseInt(TxtThreads.Text, _options.Threads, 1, 128);
        ChkStrict.IsEnabled = _options.Incremental;
        TxtRetries.IsEnabled = _options.Retry;
        TxtWait.IsEnabled = _options.Retry;
        TxtThreads.IsEnabled = _options.Incremental;
    }

    private static int ParseInt(string text, int fallback, int min, int max)
    {
        return int.TryParse(text.Trim(), out var value) ? Math.Clamp(value, min, max) : fallback;
    }

    private void RefreshPreview()
    {
        ChkStrict.IsEnabled = _options.Incremental;
        TxtRetries.IsEnabled = _options.Retry;
        TxtWait.IsEnabled = _options.Retry;
        TxtThreads.IsEnabled = _options.Incremental;
        BtnReset.IsEnabled = !_options.Automatic;

        if (_dest == null || _sources.Count == 0)
        {
            WriteText.Text = "预计写入 · —";
            ReasonText.Text = "选择来源和目标目录后显示预计写入与命令行。";
            ReasonText.Foreground = Ui.Brush("TextSecondaryBrush");
            CommandText.Text = "";
            CommandCard.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var plan = new CopyEngine().Plan(_sources, _dest, _options);
            WriteText.Text = $"预计写入 · {Fmt.Bytes(plan.Writes)}" + (plan.Count > 0 ? $" · {plan.Count} 个文件" : "");
            ReasonText.Text = plan.Blocked ?? plan.Reason;
            ReasonText.Foreground = plan.Blocked != null ? Ui.Brush("AttentionBrush") : Ui.Brush("TextSecondaryBrush");
            CommandText.Text = CopyEngine.PreviewCommand(plan);
            CommandCard.Visibility = CommandText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            WriteText.Text = "预计写入 · —";
            ReasonText.Text = ex.Message;
            ReasonText.Foreground = Ui.Brush("AttentionBrush");
            CommandText.Text = "";
            CommandCard.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        _options = new CopyOptions();
        _loading = true;
        ChkIncremental.IsChecked = _options.Incremental;
        ChkStrict.IsChecked = _options.Strict;
        ChkPreserve.IsChecked = _options.Preserve;
        ChkSkipHidden.IsChecked = _options.SkipHidden;
        ChkResume.IsChecked = _options.Resume;
        ChkRetry.IsChecked = _options.Retry;
        TxtRetries.Text = _options.Retries.ToString();
        TxtWait.Text = _options.WaitSeconds.ToString();
        TxtThreads.Text = _options.Threads.ToString();
        _loading = false;
        RefreshPreview();
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        ReadBack();
        Result = _options;
        DialogResult = true;
        Close();
    }
}
