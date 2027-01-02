using System.Windows;
using System.Windows.Input;

namespace DuoLinnk.Dialogs;

public partial class ConfirmDialog : Window
{
    public bool Result { get; private set; }

    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public static bool Show(Window owner, string title, string message, IEnumerable<string>? lines, string confirmText, string cancelText = "取消")
    {
        var dialog = new ConfirmDialog { Owner = owner };
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        var list = lines?.ToList() ?? new List<string>();
        if (list.Count == 0) dialog.ListCard.Visibility = Visibility.Collapsed;
        else dialog.Items.ItemsSource = list;
        dialog.ConfirmButton.Content = confirmText;
        dialog.CancelButton.Content = cancelText;
        dialog.ShowDialog();
        return dialog.Result;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        Result = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = false;
        Close();
    }
}
