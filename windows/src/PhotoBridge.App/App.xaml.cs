using System.Windows;
using System.Windows.Threading;

namespace PhotoBridge.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Never crash silently: show what went wrong and keep running.
        MessageBox.Show(e.Exception.Message, "PhotoBridge", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
