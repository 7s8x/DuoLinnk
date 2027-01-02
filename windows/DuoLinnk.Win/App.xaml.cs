using System.Windows;
using System.Windows.Threading;

namespace DuoLinnk;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "DuoLinnk", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
