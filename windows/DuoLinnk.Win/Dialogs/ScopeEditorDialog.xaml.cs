using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DuoLinnk.Dialogs;

public partial class ScopeEditorDialog : Window
{
    private readonly List<string> _fixed;
    private readonly List<string> _draft;

    public List<string> Result { get; private set; }

    public ScopeEditorDialog(Window owner, List<string> fixedFolders, List<string> draft)
    {
        InitializeComponent();
        Owner = owner;
        _fixed = fixedFolders.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        _draft = draft.ToList();
        Result = draft.ToList();
        Render();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Render()
    {
        ScopeList.Children.Clear();
        var secondary = (Brush)FindResource("TextSecondaryBrush");
        var iconFont = (FontFamily)FindResource("IconFont");
        foreach (var path in _fixed)
        {
            var row = new Grid { Height = 32 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = "\uE72E", FontFamily = iconFont, FontSize = 12, Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
            });
            var text = new TextBlock
            {
                Text = path, FontSize = 12.5, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path + "（来自设置）"
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            ScopeList.Children.Add(row);
        }
        if (_draft.Count == 0 && _fixed.Count == 0)
        {
            ScopeList.Children.Add(new TextBlock { Text = "尚未添加额外目录", Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 8, 0, 8) });
            return;
        }
        foreach (var path in _draft.ToList())
        {
            var row = new Grid { Height = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = path, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path
            });
            var remove = new Button { Content = "移除", Style = (Style)FindResource("PillButton"), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            var captured = path;
            remove.Click += (_, _) => { _draft.Remove(captured); Render(); };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            ScopeList.Children.Add(row);
        }
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "添加额外扫描目录", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var folder in dialog.FolderNames)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            if (_fixed.Any(p => string.Equals(p, folder, StringComparison.OrdinalIgnoreCase))) continue;
            if (_draft.Any(p => string.Equals(p, folder, StringComparison.OrdinalIgnoreCase))) continue;
            _draft.Add(folder);
        }
        Render();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnDone_Click(object sender, RoutedEventArgs e)
    {
        Result = _draft.ToList();
        DialogResult = true;
        Close();
    }
}
