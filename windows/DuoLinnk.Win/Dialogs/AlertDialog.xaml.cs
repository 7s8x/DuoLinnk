using System.Windows;
using System.Windows.Input;

namespace DuoLinnk.Dialogs;

public partial class AlertDialog : Window
{
    public AlertDialog()
    {
        InitializeComponent();
    }

    public static void Show(Window owner, string message)
    {
        var dialog = new AlertDialog { Owner = owner };
        dialog.MessageText.Text = message;
        dialog.ShowDialog();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();
}
