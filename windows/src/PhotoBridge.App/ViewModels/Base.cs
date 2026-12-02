using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using PhotoBridge.App.Services;
using PhotoBridge.Core;

namespace PhotoBridge.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public RelayCommand(Action execute) : this(_ => execute()) { }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => execute(parameter);
}

/// <summary>One thumbnail in the grid: a PC/drive comparison item, or a phone file.</summary>
public sealed class TileVM : ObservableObject
{
    static readonly Brush PcBrush = Frozen(0x2D, 0x7B, 0xFF);
    static readonly Brush DriveBrush = Frozen(0x8A, 0x3C, 0xF0);
    static readonly Brush BothBrush = Frozen(0x22, 0xA5, 0x5B);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public TileVM(CompareItem item) { Item = item; Id = item.Id; }
    public TileVM(PhoneFile phone) { Phone = phone; Id = "phone:" + phone.DevicePath; }

    public string Id { get; }
    public CompareItem? Item { get; }
    public PhoneFile? Phone { get; }
    public bool IsPhone => Phone is not null;

    public string Title => Item?.Name ?? Phone!.Name;
    public long Size => Item?.Size ?? Phone!.Size;
    public string SizeText => Size > 0 ? Format.Bytes(Size) : "";
    public bool IsVideo => Item?.IsVideo ?? Phone!.IsVideo;
    public string DurationText => Item is { } i && i.Duration > 0 ? Format.Duration(i.Duration) : "Video";
    public DateTime? Date => Item?.Date ?? Phone?.Date;

    /// <summary>The local file used for the thumbnail (PC copy preferred), or null for phone files.</summary>
    public string? ThumbnailPath => Item?.Pc?.Path ?? Item?.Drive?.Path;

    // Status badge (library mode)
    public string StatusGlyph => Item?.Status switch
    {
        MatchStatus.Both => "",       // checkmark
        MatchStatus.PcOnly => "",     // PC
        MatchStatus.DriveOnly => "",  // drive
        _ => "",
    };
    public Brush StatusBrush => Item?.Status switch
    {
        MatchStatus.Both => BothBrush,
        MatchStatus.PcOnly => PcBrush,
        _ => DriveBrush,
    };
    public string StatusTip => Item?.Status switch
    {
        MatchStatus.Both => "On the PC and on the drive",
        MatchStatus.PcOnly => "Only on the PC",
        MatchStatus.DriveOnly => "Only on the drive",
        _ => "",
    };
    public bool ShowStatus => Item is not null;

    // Phone dots
    bool _onPc, _onDrive;
    public bool OnPc { get => _onPc; set { if (Set(ref _onPc, value)) Raise(nameof(PcDotTip)); } }
    public bool OnDrive { get => _onDrive; set { if (Set(ref _onDrive, value)) Raise(nameof(DriveDotTip)); } }
    public string PcDotTip => OnPc ? "Already on the PC" : "Not on the PC";
    public string DriveDotTip => OnDrive ? "Already on the drive" : "Not on the drive";

    bool _isSelected, _showCheck;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool ShowCheck { get => _showCheck; set => Set(ref _showCheck, value); }

    int _dupCount;
    public int DupCount { get => _dupCount; set { if (Set(ref _dupCount, value)) Raise(nameof(HasDuplicates)); } }
    public bool HasDuplicates => DupCount > 1;

    public void Refresh() => RaiseAll();
}

public sealed class TileRow(IReadOnlyList<TileVM> tiles)
{
    public IReadOnlyList<TileVM> Tiles { get; } = tiles;
}

public sealed class FilterRowVM(string title, string glyph, Brush tint, Action onClick) : ObservableObject
{
    public string Title { get; } = title;
    public string Glyph { get; } = glyph;
    public Brush Tint { get; } = tint;
    public ICommand Command { get; } = new RelayCommand(onClick);

    string _detail = "";
    public string Detail { get => _detail; set => Set(ref _detail, value); }

    string _count = "";
    public string Count { get => _count; set => Set(ref _count, value); }

    bool _isActive;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
}

public sealed record PhoneRowVM(PhoneInfo Info, ICommand Open)
{
    public string Name => Info.Name;
}

public sealed record DriveRowVM(string Root, string Label, string Detail, ICommand Use);

public sealed class DuplicateCopyVM(CompareItem item, ICommand show)
{
    public string Name => item.Name;
    public string Where => item.Status switch
    {
        MatchStatus.Both => "On PC and drive",
        MatchStatus.PcOnly => System.IO.Path.GetDirectoryName(item.Pc!.Path) ?? "On PC",
        _ => System.IO.Path.GetDirectoryName(item.Drive!.Path) ?? "On drive",
    };
    public string SizeText => Format.Bytes(item.Size);
    public string Id => item.Id;
    public ICommand Show { get; } = show;
}
