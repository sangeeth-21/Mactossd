using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoBridge.App.Services;
using PhotoBridge.App.ViewModels;

namespace PhotoBridge.App.Views;

/// <summary>
/// A grid thumbnail. Containers are recycled while scrolling, so the thumbnail is (re)loaded whenever
/// the DataContext changes, and a late result for a previous tile is ignored.
/// </summary>
public partial class TileControl : UserControl
{
    int _loadToken;

    public TileControl()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _ = LoadAsync();
        MouseLeftButtonDown += OnClick;
        ContextMenuOpening += OnContextMenuOpening;
        ContextMenu = new ContextMenu();
    }

    MainViewModel? Main => Window.GetWindow(this)?.DataContext as MainViewModel;

    async Task LoadAsync()
    {
        var token = ++_loadToken;
        SetImage(null);
        if (DataContext is not TileVM tile) return;
        int px = (int)Math.Min(512, Math.Max(128, Math.Ceiling(ActualWidthOrDefault() * 1.5 / 64) * 64));

        BitmapSource? image = null;
        if (tile.ThumbnailPath is { } path)
        {
            image = ThumbnailService.Shared.Cached(ThumbnailService.Key(path, px));
            if (image is null)
            {
                await Task.Delay(30);                 // skip tiles that scroll past quickly
                if (token != _loadToken) return;
                image = await ThumbnailService.Shared.FileAsync(path, px);
            }
        }
        else if (tile.Phone is { } phone && Main is { } vm)
        {
            var key = "phone|" + phone.DevicePath;
            image = ThumbnailService.Shared.Cached(key);
            if (image is null)
            {
                await Task.Delay(60);
                if (token != _loadToken) return;
                image = await vm.PhoneThumbnailAsync(phone);
                if (image is not null) ThumbnailService.Shared.Put(key, image);
            }
        }
        if (token == _loadToken) SetImage(image);
    }

    double ActualWidthOrDefault() => Main?.TileWidth ?? 170;

    void SetImage(BitmapSource? image)
    {
        Photo.Background = image is null
            ? new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x80))
            : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        Placeholder.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is TileVM tile && Main is { } vm)
        {
            vm.Click(tile, e.ClickCount);
            e.Handled = true;
        }
    }

    void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not TileVM tile || Main is not { } vm) { e.Handled = true; return; }
        if (!tile.IsSelected) vm.Select(tile);

        var menu = ContextMenu!;
        menu.Items.Clear();
        menu.Items.Add(Item("Open Viewer", () => vm.OpenViewer(tile)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy to Drive", () => vm.CopyToDriveCommand.Execute(null)));
        menu.Items.Add(Item("Copy to PC", () => vm.CopyToPcCommand.Execute(null)));
        if (!tile.IsPhone)
        {
            menu.Items.Add(Item("Save to Phone", () => vm.SaveToPhoneCommand.Execute(null)));
            if (tile.ThumbnailPath is { } path)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Show in Explorer", () =>
                    System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"")));
                menu.Items.Add(Item("Open with default app", () =>
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Delete…", () => vm.DeleteCommand.Execute(null)));
        }
    }

    static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
