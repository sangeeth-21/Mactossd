using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PhotoBridge.App;

public partial class App : Application
{
    /// <summary>
    /// Set by "--smoke-test &lt;pcFolder&gt; &lt;driveFolder&gt; &lt;resultFile&gt;" (used by CI only): the app opens normally,
    /// scans the two folders, writes the comparison result to resultFile and exits. Settings are not saved.
    /// </summary>
    public static (string Pc, string Drive, string Result)? SmokeTest { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length == 4 && e.Args[0] == "--smoke-test")
            SmokeTest = (e.Args[1], e.Args[2], e.Args[3]);
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (SmokeTest is { } smoke)
        {
            File.WriteAllText(smoke.Result, "ERROR: " + e.Exception);
            Shutdown(1);
            return;
        }
        // Never crash silently: show what went wrong and keep running.
        MessageBox.Show(e.Exception.Message, "PhotoBridge", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
