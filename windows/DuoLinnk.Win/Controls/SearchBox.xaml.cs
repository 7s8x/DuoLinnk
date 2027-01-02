using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DuoLinnk.Controls;

public partial class SearchBox : UserControl
{
    public event Action<string>? TextChangedAction;

    public SearchBox()
    {
        InitializeComponent();
        Input.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearButton.Visibility = Input.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            TextChangedAction?.Invoke(Input.Text);
        };
        ClearButton.Click += (_, _) => { Input.Text = ""; Input.Focus(); };
        Shell.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            var focused = Shell.IsKeyboardFocusWithin;
            Shell.BorderBrush = focused
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("InputBorderBrush");
            Shell.BorderThickness = new Thickness(focused ? 1.5 : 1);
        };
        Loaded += (_, _) => Input.Focus();
    }

    public string Prompt
    {
        get => Placeholder.Text;
        set => Placeholder.Text = value;
    }

    public string Text
    {
        get => Input.Text;
        set => Input.Text = value ?? "";
    }

    public void FocusInput() => Input.Focus();
}
