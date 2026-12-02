using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoBridge.App.Services;
using PhotoBridge.App.ViewModels;
using PhotoBridge.Core;

namespace PhotoBridge.App.Views;

/// <summary>Large viewer. When an item is on both the PC and the drive, both copies are shown side by side.</summary>
public partial class ViewerWindow : Window
{
    readonly MainViewModel _vm;
    TileVM _tile;
    int _token;
    readonly List<MediaElement> _players = new();

    public ViewerWindow(MainViewModel vm, TileVM tile)
    {
        InitializeComponent();
        _vm = vm;
        _tile = tile;
        PreviewKeyDown += OnKeyDown;
        Closed += (_, _) => StopPlayers();
        Loaded += (_, _) => Show(_tile);
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left) { Step(-1); e.Handled = true; }
        else if (e.Key == Key.Right) { Step(1); e.Handled = true; }
    }

    void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    void Next_Click(object sender, RoutedEventArgs e) => Step(1);
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Step(int offset)
    {
        if (_vm.Neighbor(_tile, offset) is { } next)
        {
            _tile = next;
            _vm.Select(next);
            Show(next);
        }
    }

    void StopPlayers()
    {
        foreach (var p in _players) { try { p.Stop(); p.Close(); } catch { } }
        _players.Clear();
    }

    void Show(TileVM tile)
    {
        var token = ++_token;
        StopPlayers();
        TitleText.Text = tile.Title;
        var parts = new List<string> { Format.Date(tile.Date) };
        if (tile.Item is { } item && item.Width > 0) parts.Add($"{item.Width} × {item.Height}");
        if (tile.Size > 0) parts.Add(Format.Bytes(tile.Size));
        InfoText.Text = string.Join("  ·  ", parts);
        PrevButton.IsEnabled = _vm.Neighbor(tile, -1) is not null;
        NextButton.IsEnabled = _vm.Neighbor(tile, 1) is not null;

        Panes.Children.Clear();
        Panes.ColumnDefinitions.Clear();
        var sources = new List<(string Label, Brush Tint, string? Path)>();
        if (tile.Item?.Pc is { } pc) sources.Add(("On this PC", new SolidColorBrush(Color.FromRgb(0x2D, 0x7B, 0xFF)), pc.Path));
        if (tile.Item?.Drive is { } drive) sources.Add(("On the drive", new SolidColorBrush(Color.FromRgb(0x8A, 0x3C, 0xF0)), drive.Path));
        if (tile.Phone is not null) sources.Add(("On the phone", Brushes.MediumPurple, null));

        for (int i = 0; i < sources.Count; i++)
        {
            Panes.ColumnDefinitions.Add(new ColumnDefinition());
            var pane = BuildPane(sources[i].Label, sources[i].Tint, sources[i].Path, tile, token);
            Grid.SetColumn(pane, i);
            Panes.Children.Add(pane);
        }
    }

    FrameworkElement BuildPane(string label, Brush tint, string? path, TileVM tile, int token)
    {
        var dock = new DockPanel { Margin = new Thickness(6) };
        var header = new TextBlock
        {
            Text = path is null ? label : $"{label}  ·  {path}",
            Foreground = tint,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 2, 4, 6),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        if (path is not null && MediaTypes.IsVideo(path))
        {
            var player = new MediaElement
            {
                Source = new Uri(path),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Stop,
                Stretch = Stretch.Uniform,
                ScrubbingEnabled = true,
            };
            _players.Add(player);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var play = new Button { Content = "▶ Play", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0) };
            var pause = new Button { Content = "❚❚ Pause", Padding = new Thickness(12, 4, 12, 4) };
            play.Click += (_, _) => player.Play();
            pause.Click += (_, _) => player.Pause();
            controls.Children.Add(play);
            controls.Children.Add(pause);
            DockPanel.SetDock(controls, Dock.Bottom);
            dock.Children.Add(controls);
            dock.Children.Add(player);
            player.Loaded += (_, _) => { player.Play(); player.Pause(); };   // show the first frame
            return dock;
        }

        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        dock.Children.Add(image);
        _ = LoadImageAsync(image, path, tile, token);
        return dock;
    }

    async Task LoadImageAsync(Image target, string? path, TileVM tile, int token)
    {
        BitmapSource? image;
        if (path is null)
        {
            image = tile.Phone is { } phone ? await _vm.PhoneThumbnailAsync(phone) : null;
        }
        else
        {
            image = ThumbnailService.Shared.Cached(ThumbnailService.Key(path, 512));
            if (image is not null && token == _token) target.Source = image;
            // Full quality via WIC; falls back to a large shell thumbnail for formats WIC can't decode.
            image = await Task.Run(() => ShellImage.Decode(path, 2560)) ?? await ThumbnailService.Shared.FileAsync(path, 1600);
        }
        if (token == _token && image is not null) target.Source = image;
    }
}
