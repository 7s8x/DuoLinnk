using System.Windows;
using System.Windows.Input;
using DuoLinnk.Core;

namespace DuoLinnk.Dialogs;

public partial class RepairSheetDialog : Window
{
    private readonly List<RepairRow> _rows;

    public List<Entry> Selected { get; private set; } = new();

    public RepairSheetDialog(Window owner, Job job)
    {
        InitializeComponent();
        Owner = owner;
        var accent = Ui.Brush("AccentBrush");
        var attention = Ui.Brush("AttentionBrush");
        _rows = job.Candidates.Select(e => new RepairRow
        {
            Entry = e,
            Src = e.Src,
            Dst = "→ " + e.Dst,
            CheckText = e.Check,
            CheckBrush = e.Check == "新增文件" ? accent : attention
        }).ToList();
        foreach (var row in _rows) row.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(RepairRow.Selected)) UpdateCount(); };
        RowList.ItemsSource = _rows;
        UpdateCount();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void UpdateCount()
    {
        var count = _rows.Count(r => r.Selected);
        CountText.Text = $"已选 {count} / {_rows.Count}";
        BtnConfirm.Content = $"确认补建 {count} 项";
        BtnConfirm.IsEnabled = count > 0;
    }

    private void BtnAll_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Selected = true; }

    private void BtnMissing_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Selected = r.MissingOnly; }

    private void BtnClear_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Selected = false; }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        Selected = _rows.Where(r => r.Selected).Select(r => r.Entry).ToList();
        if (Selected.Count == 0) return;
        DialogResult = true;
        Close();
    }
}
