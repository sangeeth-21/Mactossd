using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using PhotoBridge.App.ViewModels;

namespace PhotoBridge.App.Views;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Loaded += async (_, _) =>
        {
            await _vm.InitializeAsync();
            if (App.SmokeTest is { } smoke)
            {
                await Task.Delay(1500);                              // let the grid render and thumbnails load
                System.IO.File.WriteAllText(smoke.Result, "OK " + _vm.SmokeReport());
                Application.Current.Shutdown(0);
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    void Grid_SizeChanged(object sender, SizeChangedEventArgs e) => _vm.SetGridWidth(e.NewSize.Width);

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Shortcuts never fire while typing in a text box (search), so Delete/Space/Ctrl+A stay text edits there.
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape:
                if (_vm.SelectMode) _vm.SelectMode = false; else _vm.ClearSelection();
                break;
            case Key.A when ctrl:
                _vm.ToggleSelectAll();
                break;
            case Key.D when ctrl:
                _vm.ClearSelection();
                break;
            case Key.Delete:
                _vm.DeleteCommand.Execute(null);     // always asks first
                break;
            case Key.Space:
                _vm.OpenViewer(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _vm.Shutdown();
        base.OnClosing(e);
    }
}
