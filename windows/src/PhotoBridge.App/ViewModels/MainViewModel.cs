using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PhotoBridge.App.Services;
using PhotoBridge.App.Views;
using PhotoBridge.Core;

namespace PhotoBridge.App.ViewModels;

public enum PhoneFilter { All, NotOnDrive, NotOnPc, New, BackedUp }

public sealed class MainViewModel : ObservableObject
{
    readonly Settings _settings = Settings.Load();
    readonly MetadataCache _cache = new(Path.Combine(Settings.DataFolder, "metadata.json"));
    readonly AnalysisService _analysis = new();
    readonly PhoneService _phone = new();

    List<MediaFile> _pc = new();
    List<MediaFile> _drive = new();
    List<CompareItem> _items = new();
    Dictionary<string, CompareItem> _byId = new();
    readonly Dictionary<string, TileVM> _tiles = new();
    readonly Dictionary<string, JunkFlags> _metaFlags = new();
    List<TileVM> _visible = new();
    readonly HashSet<string> _selected = new();
    string? _anchor;
    List<DuplicateGroup> _groups = new();
    Dictionary<string, int> _dupOf = new();
    List<PhoneFile> _phoneFiles = new();
    CancellationTokenSource? _activityCts;
    CancellationTokenSource? _pcScanCts, _driveScanCts;

    public MainViewModel()
    {
        if (App.SmokeTest is { } smoke)
        {
            _settings.PcFolder = smoke.Pc;
            _settings.DriveFolder = smoke.Drive;
        }
        _thumbnailSize = _settings.ThumbnailSize;
        _sort = Enum.TryParse<SortOrder>(_settings.SortOrder, out var s) ? s : SortOrder.Newest;

        CompareRows =
        [
            new FilterRowVM("All Images", "", Brushes.Gray, () => SetCompare(CompareFilter.All)),
            new FilterRowVM("In Both", "", new SolidColorBrush(Color.FromRgb(0x22, 0xA5, 0x5B)), () => SetCompare(CompareFilter.Both)),
            new FilterRowVM("Only on PC", "", new SolidColorBrush(Color.FromRgb(0x2D, 0x7B, 0xFF)), () => SetCompare(CompareFilter.PcOnly)),
            new FilterRowVM("Only on Drive", "", new SolidColorBrush(Color.FromRgb(0x8A, 0x3C, 0xF0)), () => SetCompare(CompareFilter.DriveOnly)),
        ];
        JunkRows = Enum.GetValues<JunkCategory>().Select(c => new FilterRowVM(c.Title(), JunkGlyph(c), JunkTint(c), () => ToggleJunk(c)) { Detail = c.Detail() }).ToList();
        PhoneFilterRows =
        [
            new FilterRowVM("All", "", Brushes.Gray, () => SetPhoneFilter(PhoneFilter.All)),
            new FilterRowVM("Not on Drive", "", new SolidColorBrush(Color.FromRgb(0x8A, 0x3C, 0xF0)), () => SetPhoneFilter(PhoneFilter.NotOnDrive)),
            new FilterRowVM("Not on PC", "", new SolidColorBrush(Color.FromRgb(0x2D, 0x7B, 0xFF)), () => SetPhoneFilter(PhoneFilter.NotOnPc)),
            new FilterRowVM("New (in neither)", "", Brushes.Orange, () => SetPhoneFilter(PhoneFilter.New)),
            new FilterRowVM("Backed Up", "", new SolidColorBrush(Color.FromRgb(0x22, 0xA5, 0x5B)), () => SetPhoneFilter(PhoneFilter.BackedUp)),
        ];

        ShowAllCommand = new RelayCommand(ShowAll);
        ChoosePcFolderCommand = new RelayCommand(ChoosePcFolder);
        ChooseDriveFolderCommand = new RelayCommand(() => ChooseDriveFolder(null));
        RescanCommand = new RelayCommand(() => _ = RescanAllAsync());
        SelectAllCommand = new RelayCommand(ToggleSelectAll);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        CopyToDriveCommand = new RelayCommand(() => _ = CopyToDriveAsync());
        CopyToPcCommand = new RelayCommand(() => _ = CopyToPcAsync());
        SaveToPhoneCommand = new RelayCommand(() => _ = SaveToPhoneAsync(SelectedItems));
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(SelectedItems));
        StopCommand = new RelayCommand(() => _activityCts?.Cancel());
        FindDuplicatesCommand = new RelayCommand(() => _ = FindDuplicatesAsync());
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync());
        RefreshPhonesCommand = new RelayCommand(RefreshPhones);
        ClosePhoneCommand = new RelayCommand(ClosePhone);
        OpenViewerCommand = new RelayCommand(() => OpenViewer(null));
        ClearCachesCommand = new RelayCommand(ClearCaches);
        RefreshStorageCommand = new RelayCommand(RefreshStorage);
        KeepThisDeleteOthersCommand = new RelayCommand(() =>
        {
            if (Inspected is { } item) _ = DeleteAsync(DuplicatesOf(item));
        });
    }

    // ───────────────────────────── Commands ─────────────────────────────
    public ICommand ShowAllCommand { get; }
    public ICommand ChoosePcFolderCommand { get; }
    public ICommand ChooseDriveFolderCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand CopyToDriveCommand { get; }
    public ICommand CopyToPcCommand { get; }
    public ICommand SaveToPhoneCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand FindDuplicatesCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand RefreshPhonesCommand { get; }
    public ICommand ClosePhoneCommand { get; }
    public ICommand OpenViewerCommand { get; }
    public ICommand ClearCachesCommand { get; }
    public ICommand RefreshStorageCommand { get; }
    public ICommand KeepThisDeleteOthersCommand { get; }

    // ───────────────────────────── Sidebar collections ─────────────────────────────
    public List<FilterRowVM> CompareRows { get; }
    public List<FilterRowVM> JunkRows { get; }
    public List<FilterRowVM> PhoneFilterRows { get; }
    public ObservableCollection<PhoneRowVM> Phones { get; } = new();
    public ObservableCollection<DriveRowVM> Drives { get; } = new();
    public ObservableCollection<TileRow> Rows { get; } = new();
    public ObservableCollection<DuplicateCopyVM> DuplicateCopies { get; } = new();

    // ───────────────────────────── Sources ─────────────────────────────
    public string PcFolder => _settings.PcFolder;
    public string? DriveFolder => _settings.DriveFolder;
    public string DriveFolderName => DriveFolder is null ? "Choose a drive folder" : (Path.GetFileName(DriveFolder.TrimEnd('\\')) is { Length: > 0 } n ? n : DriveFolder);
    public string PcFolderName => Path.GetFileName(PcFolder.TrimEnd('\\')) is { Length: > 0 } n ? n : PcFolder;

    string _pcStatus = "Not scanned", _driveStatus = "No folder selected";
    public string PcStatus { get => _pcStatus; set => Set(ref _pcStatus, value); }
    public string DriveStatus { get => _driveStatus; set => Set(ref _driveStatus, value); }

    bool _pcScanning, _driveScanning;
    public bool PcScanning { get => _pcScanning; set => Set(ref _pcScanning, value); }
    public bool DriveScanning { get => _driveScanning; set => Set(ref _driveScanning, value); }

    // ───────────────────────────── Filters ─────────────────────────────
    CompareFilter _filter = CompareFilter.All;
    JunkCategory? _junk;
    MediaFilter _media = MediaFilter.All;
    SortOrder _sort;
    string _search = "";
    PhoneFilter _phoneFilter = PhoneFilter.NotOnDrive;

    public int MediaFilterIndex
    {
        get => (int)_media;
        set { if (value >= 0 && _media != (MediaFilter)value) { _media = (MediaFilter)value; Raise(); ApplyFilters(); } }
    }

    public int SortIndex
    {
        get => (int)_sort;
        set
        {
            if (value < 0 || _sort == (SortOrder)value) return;
            _sort = (SortOrder)value;
            _settings.SortOrder = _sort.ToString();
            _settings.Save();
            Raise();
            ApplyFilters();
        }
    }

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) ApplyFilters(); }
    }

    double _thumbnailSize;
    public double ThumbnailSize
    {
        get => _thumbnailSize;
        set
        {
            if (!Set(ref _thumbnailSize, Math.Clamp(value, 100, 340))) return;
            _settings.ThumbnailSize = _thumbnailSize;
            _settings.Save();
            Raise(nameof(TileWidth));
            Raise(nameof(TileHeight));
            RebuildRows();
        }
    }
    public double TileWidth => ThumbnailSize;
    public double TileHeight => ThumbnailSize + 40;

    public bool OrganizeByDate
    {
        get => _settings.OrganizeByDate;
        set { _settings.OrganizeByDate = value; _settings.Save(); Raise(); }
    }

    public bool HasActiveFilters => _filter != CompareFilter.All || _junk is not null || _media != MediaFilter.All || !string.IsNullOrWhiteSpace(_search);

    public string ActiveFiltersText
    {
        get
        {
            var parts = new List<string>();
            if (_filter != CompareFilter.All) parts.Add(CompareRows[(int)_filter].Title);
            if (_junk is { } j) parts.Add(j.Title());
            if (_media != MediaFilter.All) parts.Add(_media == MediaFilter.Photos ? "Photos only" : "Videos only");
            if (!string.IsNullOrWhiteSpace(_search)) parts.Add($"“{_search.Trim()}”");
            return "Filtered: " + string.Join("  ·  ", parts);
        }
    }

    public string Title => PhoneMode ? _phone.Connected?.Name ?? "Phone"
        : _junk is { } j ? j.Title() : CompareRows[(int)_filter].Title;

    // ───────────────────────────── Select mode & selection ─────────────────────────────
    bool _selectMode;
    public bool SelectMode
    {
        get => _selectMode;
        set
        {
            if (!Set(ref _selectMode, value)) return;
            foreach (var t in _visible) t.ShowCheck = value;
            Raise(nameof(StatusText));
        }
    }

    public int SelectionCount => _selected.Count;
    public bool HasSelection => _selected.Count > 0;
    public bool AllSelected => _visible.Count > 0 && _visible.All(t => _selected.Contains(t.Id));
    public string SelectAllLabel => AllSelected ? "Deselect All" : "Select All";

    public List<CompareItem> SelectedItems => _selected.Select(id => _byId.GetValueOrDefault(id)).OfType<CompareItem>().ToList();
    List<PhoneFile> SelectedPhoneFiles => _visible.Concat(_tiles.Values).Where(t => t.Phone is not null && _selected.Contains(t.Id))
        .Select(t => t.Phone!).Distinct().ToList();

    public void Click(TileVM tile, int clickCount)
    {
        var mods = Keyboard.Modifiers;
        if (SelectMode && !mods.HasFlag(ModifierKeys.Shift))
        {
            if (clickCount >= 2) return;       // 2nd click of a double-click must not undo the 1st
            Toggle(tile);
            _anchor = tile.Id;
            SelectionChanged();
            return;
        }
        if (clickCount >= 2)
        {
            SelectOnly(tile);
            OpenViewer(tile);
            return;
        }
        if (mods.HasFlag(ModifierKeys.Control)) Toggle(tile);
        else if (mods.HasFlag(ModifierKeys.Shift) && _anchor is not null)
        {
            int a = _visible.FindIndex(t => t.Id == _anchor), b = _visible.IndexOf(tile);
            if (a >= 0 && b >= 0)
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) { _selected.Add(_visible[i].Id); _visible[i].IsSelected = true; }
            SelectionChanged();
            return;
        }
        else SelectOnly(tile);
        _anchor = tile.Id;
        SelectionChanged();
    }

    void Toggle(TileVM tile)
    {
        if (!_selected.Remove(tile.Id)) _selected.Add(tile.Id);
        tile.IsSelected = _selected.Contains(tile.Id);
    }

    void SelectOnly(TileVM tile)
    {
        foreach (var id in _selected) if (_tiles.TryGetValue(id, out var t)) t.IsSelected = false;
        _selected.Clear();
        _selected.Add(tile.Id);
        tile.IsSelected = true;
    }

    public void ToggleSelectAll()
    {
        if (AllSelected) { ClearSelection(); return; }
        foreach (var t in _visible) { _selected.Add(t.Id); t.IsSelected = true; }
        SelectionChanged();
    }

    public void ClearSelection()
    {
        foreach (var id in _selected) if (_tiles.TryGetValue(id, out var t)) t.IsSelected = false;
        _selected.Clear();
        SelectionChanged();
    }

    void SelectionChanged()
    {
        Raise(nameof(SelectionCount));
        Raise(nameof(HasSelection));
        Raise(nameof(AllSelected));
        Raise(nameof(SelectAllLabel));
        Raise(nameof(StatusText));
        UpdateInspector();
    }

    // ───────────────────────────── Startup & scanning ─────────────────────────────
    public async Task InitializeAsync()
    {
        RefreshDrives();
        RefreshPhones();
        RefreshStorage();
        await RescanAllAsync();
    }

    public async Task RescanAllAsync()
    {
        await Task.WhenAll(ScanPcAsync(), ScanDriveAsync());
        await RematchAsync();
    }

    async Task ScanPcAsync()
    {
        _pcScanCts?.Cancel();
        var cts = _pcScanCts = new CancellationTokenSource();
        PcScanning = true;
        PcStatus = "Scanning…";
        try
        {
            var progress = new Progress<ScanProgress>(p => PcStatus = p.Message);
            _pc = await MediaScanner.ScanAsync(PcFolder, _cache, progress, cts.Token);
            PcStatus = CountText(_pc);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _pc = new(); PcStatus = e.Message; }
        finally { if (cts == _pcScanCts) PcScanning = false; }
    }

    async Task ScanDriveAsync()
    {
        _driveScanCts?.Cancel();
        if (DriveFolder is null) { _drive = new(); DriveStatus = "No folder selected"; return; }
        var cts = _driveScanCts = new CancellationTokenSource();
        DriveScanning = true;
        DriveStatus = "Scanning…";
        try
        {
            var progress = new Progress<ScanProgress>(p => DriveStatus = p.Message);
            _drive = await MediaScanner.ScanAsync(DriveFolder, _cache, progress, cts.Token);
            DriveStatus = CountText(_drive);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _drive = new(); DriveStatus = Directory.Exists(DriveFolder) ? e.Message : "Drive not connected"; }
        finally { if (cts == _driveScanCts) DriveScanning = false; RefreshStorage(); }
    }

    static string CountText(List<MediaFile> files)
    {
        int videos = files.Count(f => f.IsVideo);
        return $"{files.Count - videos:N0} photos · {videos:N0} videos · {Format.Bytes(files.Sum(f => f.Size))}";
    }

    async Task RematchAsync()
    {
        var pc = _pc;
        var drive = _drive;
        _items = await Task.Run(() => Matcher.Match(pc, drive));
        _byId = _items.ToDictionary(i => i.Id);
        _metaFlags.Clear();
        foreach (var key in _tiles.Keys.Where(k => !k.StartsWith("phone:") && !_byId.ContainsKey(k)).ToList()) _tiles.Remove(key);
        foreach (var item in _items)
        {
            if (_tiles.TryGetValue(item.Id, out var t) && ReferenceEquals(t.Item, item)) continue;
            _tiles[item.Id] = new TileVM(item);
        }
        _selected.RemoveWhere(id => !_tiles.ContainsKey(id));
        if (_groups.Count > 0) SetDuplicateGroups(_groups);
        UpdatePhoneMatches();
        ApplyFilters();
    }

    public void ChoosePcFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose your photos folder on this PC", InitialDirectory = PcFolder };
        if (dialog.ShowDialog() != true) return;
        _settings.PcFolder = dialog.FolderName;
        _settings.Save();
        Raise(nameof(PcFolder));
        Raise(nameof(PcFolderName));
        _ = ScanPcAsync().ContinueWith(_ => RematchAsync(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void ChooseDriveFolder(string? start)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the folder on your external drive" };
        if (start is not null) dialog.InitialDirectory = start;
        else if (DriveFolder is not null) dialog.InitialDirectory = DriveFolder;
        if (dialog.ShowDialog() != true) return;
        SetDriveFolder(dialog.FolderName);
    }

    void SetDriveFolder(string folder)
    {
        _settings.DriveFolder = folder;
        _settings.Save();
        Raise(nameof(DriveFolder));
        Raise(nameof(DriveFolderName));
        RefreshStorage();
        _ = ScanDriveAsync().ContinueWith(_ => RematchAsync(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void RefreshDrives()
    {
        Drives.Clear();
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                if (string.Equals(d.RootDirectory.FullName, system, StringComparison.OrdinalIgnoreCase)) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                var root = d.RootDirectory.FullName;
                Drives.Add(new DriveRowVM(root, label, $"{Format.Bytes(d.AvailableFreeSpace)} free of {Format.Bytes(d.TotalSize)} · {d.DriveFormat}",
                    new RelayCommand(() => ChooseDriveFolder(root))));
            }
            catch { }
        }
    }

    // ───────────────────────────── Filtering & grid rows ─────────────────────────────
    public void ShowAll()
    {
        if (PhoneMode) ClosePhone();
        _filter = CompareFilter.All;
        _junk = null;
        _media = MediaFilter.All;
        Raise(nameof(MediaFilterIndex));
        _search = "";
        Raise(nameof(SearchText));
        ApplyFilters();
    }

    void SetCompare(CompareFilter f)
    {
        if (PhoneMode) ClosePhone();
        _filter = f;
        _junk = null;          // clicking a Compare row always leaves the Unwanted category
        ApplyFilters();
    }

    void ToggleJunk(JunkCategory c)
    {
        if (PhoneMode) ClosePhone();
        _junk = _junk == c ? null : c;
        ApplyFilters();
        if (_junk == JunkCategory.Duplicates && !DuplicatesScanned) _ = FindDuplicatesAsync();
    }

    void SetPhoneFilter(PhoneFilter f) { _phoneFilter = f; ApplyFilters(); }

    JunkFlags FlagsOf(CompareItem item)
    {
        if (!_metaFlags.TryGetValue(item.Id, out var meta)) _metaFlags[item.Id] = meta = JunkRules.FromMetadata(item);
        var flags = meta;
        if (item.Pc is { } p && _analysis.Cached(p) is { } a1) flags |= a1;
        if (item.Drive is { } d && _analysis.Cached(d) is { } a2) flags |= a2;
        if (_dupOf.ContainsKey(item.Id)) flags |= JunkFlags.Duplicate;
        return flags;
    }

    public void ApplyFilters()
    {
        var q = _search.Trim();
        List<TileVM> visible;
        if (PhoneMode)
        {
            var counts = new int[5];
            visible = new();
            foreach (var f in _phoneFiles)
            {
                if (q.Length > 0 && !f.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                if (_media == MediaFilter.Photos && f.IsVideo || _media == MediaFilter.Videos && !f.IsVideo) continue;
                var tile = PhoneTile(f);
                bool[] passes = [true, !tile.OnDrive, !tile.OnPc, !tile.OnDrive && !tile.OnPc, tile.OnDrive && tile.OnPc];
                for (int i = 0; i < 5; i++) if (passes[i]) counts[i]++;
                if (passes[(int)_phoneFilter]) visible.Add(tile);
            }
            for (int i = 0; i < 5; i++) { PhoneFilterRows[i].Count = counts[i].ToString("N0"); PhoneFilterRows[i].IsActive = i == (int)_phoneFilter; }
        }
        else
        {
            var compareCounts = new int[4];
            var junkCounts = new int[5];
            var list = new List<CompareItem>(_items.Count);
            foreach (var item in _items)
            {
                if (!item.Matches(_media)) continue;
                if (q.Length > 0 && !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !(item.Pc?.Path.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                    && !(item.Drive?.Path.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)) continue;
                var flags = FlagsOf(item);
                bool passesJunk = _junk is not { } j || flags.HasFlag(j.Flag());
                bool passesCompare = item.Matches(_filter);
                if (passesJunk)
                {
                    compareCounts[0]++;
                    compareCounts[1 + (int)item.Status]++;
                }
                if (passesCompare)
                    foreach (var c in Enum.GetValues<JunkCategory>())
                        if (flags.HasFlag(c.Flag())) junkCounts[(int)c]++;
                if (passesJunk && passesCompare) list.Add(item);
            }
            IEnumerable<CompareItem> sorted = _sort switch
            {
                SortOrder.Oldest => list.OrderBy(i => i.Date ?? DateTime.MaxValue),
                SortOrder.Name => list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
                SortOrder.Size => list.OrderByDescending(i => i.Size),
                _ => list.OrderByDescending(i => i.Date ?? DateTime.MinValue),
            };
            if (_junk == JunkCategory.Duplicates)
                sorted = sorted.OrderBy(i => _dupOf.GetValueOrDefault(i.Id, int.MaxValue));
            visible = sorted.Select(i => _tiles[i.Id]).ToList();

            for (int i = 0; i < 4; i++)
            {
                CompareRows[i].Count = compareCounts[i].ToString("N0");
                CompareRows[i].IsActive = _junk is null && !PhoneMode && i == (int)_filter;
            }
            foreach (var c in Enum.GetValues<JunkCategory>())
            {
                var row = JunkRows[(int)c];
                bool pending = c == JunkCategory.Duplicates ? !DuplicatesScanned
                    : c is JunkCategory.Documents or JunkCategory.LowQuality && !AnalysisDone;
                row.Count = pending && junkCounts[(int)c] == 0 ? "–" : junkCounts[(int)c].ToString("N0");
                row.IsActive = _junk == c;
            }
            foreach (var t in visible) t.DupCount = _dupOf.TryGetValue(t.Id, out var g) ? _groups[g].ItemIds.Count : 0;
        }

        foreach (var t in visible)
        {
            t.ShowCheck = SelectMode;
            t.IsSelected = _selected.Contains(t.Id);
        }
        _visible = visible;
        RebuildRows();

        Raise(nameof(Title));
        Raise(nameof(HasActiveFilters));
        Raise(nameof(ActiveFiltersText));
        Raise(nameof(IsShowingAll));
        Raise(nameof(TotalCountText));
        Raise(nameof(AllSelected));
        Raise(nameof(SelectAllLabel));
        Raise(nameof(StatusText));
        UpdateSummary();
        UpdateInspector();
    }

    public bool IsShowingAll => !PhoneMode && !HasActiveFilters;
    public string TotalCountText => _items.Count.ToString("N0");

    int _columns = 5;
    double _gridWidth;

    public void SetGridWidth(double width)
    {
        _gridWidth = width;
        RebuildRows();
    }

    void RebuildRows()
    {
        int columns = Math.Max(1, (int)((_gridWidth - 24) / (TileWidth + 12)));
        _columns = columns;
        Rows.Clear();
        for (int i = 0; i < _visible.Count; i += columns)
            Rows.Add(new TileRow(_visible.GetRange(i, Math.Min(columns, _visible.Count - i))));
        Raise(nameof(IsEmpty));
        Raise(nameof(EmptyTitle));
        Raise(nameof(EmptyDetail));
    }

    public IReadOnlyList<TileVM> VisibleTiles => _visible;
    public bool IsEmpty => _visible.Count == 0;
    public string EmptyTitle => PcScanning || DriveScanning || PhoneLoading ? "Scanning…"
        : HasActiveFilters ? "Nothing matches these filters" : "No photos yet";
    public string EmptyDetail => PcScanning || DriveScanning || PhoneLoading ? "Reading your photos and videos."
        : HasActiveFilters ? "Click “Show All Images” to see everything." : "Choose your PC photos folder and a drive folder on the left.";

    // ───────────────────────────── Status bar ─────────────────────────────
    public string StatusText
    {
        get
        {
            if (SelectMode) return "Select Mode: click photos to select them · Esc to finish";
            long bytes = _visible.Sum(t => t.Size);
            var s = $"{_visible.Count:N0} items · {Format.Bytes(bytes)}";
            if (_selected.Count > 0)
            {
                long sel = _visible.Concat(_tiles.Values).Where(t => _selected.Contains(t.Id)).DistinctBy(t => t.Id).Sum(t => t.Size);
                s += $"   |   {_selected.Count:N0} selected · {Format.Bytes(sel)}";
            }
            return s;
        }
    }

    // ───────────────────────────── Activity (copies, deletes, scans) ─────────────────────────────
    bool _busy;
    double _progress;
    string _activityText = "";
    string _banner = "";
    bool _bannerIsError;
    public bool Busy { get => _busy; set { if (Set(ref _busy, value)) Raise(nameof(NotBusy)); } }
    public bool NotBusy => !Busy;
    public double ActivityProgress { get => _progress; set => Set(ref _progress, value); }
    public string ActivityText { get => _activityText; set => Set(ref _activityText, value); }
    public string Banner { get => _banner; set { if (Set(ref _banner, value)) Raise(nameof(HasBanner)); } }
    public bool HasBanner => Banner.Length > 0;
    public bool BannerIsError { get => _bannerIsError; set => Set(ref _bannerIsError, value); }

    async void ShowBanner(string text, bool error = false)
    {
        Banner = text;
        BannerIsError = error;
        await Task.Delay(error ? 8000 : 4500);
        if (Banner == text) Banner = "";
    }

    CancellationToken BeginActivity(string text)
    {
        _activityCts = new CancellationTokenSource();
        Busy = true;
        ActivityText = text;
        ActivityProgress = 0;
        return _activityCts.Token;
    }

    void EndActivity()
    {
        Busy = false;
        ActivityText = "";
        ActivityProgress = 0;
        RefreshStorage();
    }

    // ───────────────────────────── Copying ─────────────────────────────
    string TargetFolder(string root, DateTime? date) =>
        OrganizeByDate && date is { } d ? Path.Combine(root, Format.DateFolder(d)) : root;

    public async Task CopyToDriveAsync()
    {
        if (PhoneMode) { await CopyPhoneFilesAsync(SelectedPhoneFiles.Where(f => !PhoneTile(f).OnDrive).ToList(), toDrive: true); return; }
        await CopyItemsAsync(SelectedItems.Where(i => i.CanCopyToDrive).ToList(), toDrive: true);
    }

    public async Task CopyToPcAsync()
    {
        if (PhoneMode) { await CopyPhoneFilesAsync(SelectedPhoneFiles.Where(f => !PhoneTile(f).OnPc).ToList(), toDrive: false); return; }
        await CopyItemsAsync(SelectedItems.Where(i => i.CanCopyToPc).ToList(), toDrive: false);
    }

    public async Task CopyItemsAsync(List<CompareItem> todo, bool toDrive)
    {
        if (Busy) return;
        if (todo.Count == 0) { ShowBanner(toDrive ? "Nothing to copy: the selected photos are already on the drive." : "Nothing to copy: the selected photos are already on the PC."); return; }
        var root = toDrive ? DriveFolder : PcFolder;
        if (root is null) { ChooseDriveFolder(null); return; }
        if (!Directory.Exists(root)) { ShowBanner($"{root} isn't available. Is the drive connected?", true); return; }
        long needed = todo.Sum(i => (toDrive ? i.Pc : i.Drive)!.Size);
        if (FreeSpace(root) is long free && needed > free)
        {
            ShowBanner($"Not enough space: need {Format.Bytes(needed)}, only {Format.Bytes(free)} free.", true);
            return;
        }

        var ct = BeginActivity(toDrive ? "Copying to drive" : "Copying to PC");
        int done = 0, failed = 0;
        string? firstError = null;
        var added = new List<MediaFile>();
        try
        {
            foreach (var item in todo)
            {
                if (ct.IsCancellationRequested) break;
                var source = (toDrive ? item.Pc : item.Drive)!;
                try
                {
                    var dest = await FileOps.SafeCopyAsync(source.Path, TargetFolder(root, source.Captured ?? source.Modified), null, ct);
                    var copy = source with { Path = dest, Modified = File.GetLastWriteTime(dest) };
                    added.Add(copy);
                    if (toDrive) item.Drive = copy; else item.Pc = copy;
                    done++;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { failed++; firstError ??= $"{source.Name}: {e.Message}"; }
                ActivityText = $"{(toDrive ? "Copying to drive" : "Copying to PC")}: {done + failed} of {todo.Count}";
                ActivityProgress = (double)(done + failed) / todo.Count;
            }
        }
        finally
        {
            if (toDrive) _drive.AddRange(added); else _pc.AddRange(added);
            foreach (var item in todo) if (_tiles.TryGetValue(item.Id, out var t)) t.Refresh();
            EndActivity();
            ApplyFilters();
        }
        ShowBanner(failed == 0 ? $"Copied {done:N0} {(done == 1 ? "file" : "files")} {(toDrive ? "to the drive" : "to the PC")} at original quality."
                               : $"Copied {done:N0}. {failed} failed: {firstError}", failed > 0);
    }

    static long? FreeSpace(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace; } catch { return null; }
    }

    // ───────────────────────────── Deleting (Recycle Bin only, always confirmed) ─────────────────────────────
    public async Task DeleteAsync(List<CompareItem> items)
    {
        if (Busy || PhoneMode || items.Count == 0) return;
        var choice = DeleteDialog.Ask(Application.Current.MainWindow, items);
        if (choice == DeleteChoice.Cancel) return;
        bool fromPc = choice is DeleteChoice.FromPc or DeleteChoice.Everywhere;
        bool fromDrive = choice is DeleteChoice.FromDrive or DeleteChoice.Everywhere;

        var paths = new List<(CompareItem Item, MediaFile File, bool IsPc)>();
        foreach (var i in items)
        {
            if (fromPc && i.Pc is { } p) paths.Add((i, p, true));
            if (fromDrive && i.Drive is { } d) paths.Add((i, d, false));
        }
        var ct = BeginActivity("Moving to Recycle Bin");
        int done = 0, failed = 0;
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            foreach (var (_, file, _) in paths)
            {
                if (ct.IsCancellationRequested) break;
                if (RecycleBin.Send(file.Path)) { removed.Add(file.Path); done++; } else failed++;
            }
        });
        foreach (var (item, file, isPc) in paths)
        {
            if (!removed.Contains(file.Path)) continue;
            if (isPc) item.Pc = null; else item.Drive = null;
        }
        _pc.RemoveAll(f => removed.Contains(f.Path));
        _drive.RemoveAll(f => removed.Contains(f.Path));
        EndActivity();
        await RematchAsync();
        ShowBanner(failed == 0 ? $"Moved {done:N0} {(done == 1 ? "file" : "files")} to the Recycle Bin."
                               : $"Moved {done:N0} to the Recycle Bin. {failed} could not be moved (drives without a Recycle Bin are never deleted from).", failed > 0);
    }

    // ───────────────────────────── Duplicates & analysis ─────────────────────────────
    bool _duplicatesScanned, _analysisDone;
    public bool DuplicatesScanned { get => _duplicatesScanned; set => Set(ref _duplicatesScanned, value); }
    public bool AnalysisDone { get => _analysisDone; set => Set(ref _analysisDone, value); }

    public async Task FindDuplicatesAsync()
    {
        if (Busy || _items.Count == 0) return;
        var ct = BeginActivity("Finding duplicates");
        var items = _items.ToList();
        var progress = new Progress<double>(p => ActivityProgress = p);
        try
        {
            var groups = await Task.Run(() => DuplicateFinder.Find(items, progress, ct));
            SetDuplicateGroups(groups);
            DuplicatesScanned = true;
            ShowBanner(groups.Count == 0 ? "No duplicates found." : $"Found {groups.Count:N0} photos with {groups.Sum(g => g.ItemIds.Count - 1):N0} extra copies.");
        }
        catch (OperationCanceledException) { }
        finally { EndActivity(); ApplyFilters(); }
    }

    void SetDuplicateGroups(List<DuplicateGroup> groups)
    {
        var cleaned = new List<DuplicateGroup>();
        foreach (var g in groups)
        {
            var ids = g.ItemIds.Where(_byId.ContainsKey).ToList();
            if (ids.Count > 1) cleaned.Add(g with { Id = cleaned.Count, ItemIds = ids });
        }
        _groups = cleaned;
        _dupOf = new();
        foreach (var g in cleaned) foreach (var id in g.ItemIds) _dupOf[id] = g.Id;
    }

    List<CompareItem> DuplicatesOf(CompareItem item) =>
        _dupOf.TryGetValue(item.Id, out var g)
            ? _groups[g].ItemIds.Where(id => id != item.Id).Select(id => _byId.GetValueOrDefault(id)).OfType<CompareItem>().ToList()
            : new();

    public async Task AnalyzeAsync()
    {
        if (Busy || _items.Count == 0) return;
        var files = _items.Select(i => i.Pc ?? i.Drive!).Where(f => !f.IsVideo && _analysis.Cached(f) is null).ToList();
        if (files.Count == 0) { AnalysisDone = true; ShowBanner("All photos have already been checked."); ApplyFilters(); return; }
        var ct = BeginActivity("Checking for bills & blurry photos");
        int done = 0;
        try
        {
            var gate = new SemaphoreSlim(2);
            var tasks = files.Select(async f =>
            {
                await gate.WaitAsync(ct);   // outside try: only release what was acquired
                try { await _analysis.AnalyzeAsync(f); }
                finally
                {
                    gate.Release();
                    var n = Interlocked.Increment(ref done);
                    if (n % 10 == 0 || n == files.Count)
                    {
                        ActivityProgress = (double)n / files.Count;
                        ActivityText = $"Checked {n:N0} of {files.Count:N0} photos";
                    }
                }
            });
            await Task.WhenAll(tasks);
            AnalysisDone = true;
            ShowBanner($"Checked {files.Count:N0} photos for bills, documents and blurry shots.");
        }
        catch (OperationCanceledException) { }
        finally { _analysis.Save(); EndActivity(); ApplyFilters(); }
    }

    void ClearCaches()
    {
        _cache.Clear();
        _analysis.Clear();
        AnalysisDone = false;
        ShowBanner("Caches cleared. They will rebuild on the next scan.");
        ApplyFilters();
    }

    // ───────────────────────────── Phones ─────────────────────────────
    bool _phoneMode, _phoneLoading;
    string _phoneStatus = "Connect a phone with a USB cable, unlock it and allow access (Android: choose “File transfer”).";
    public bool PhoneMode { get => _phoneMode; set { if (Set(ref _phoneMode, value)) { Raise(nameof(LibraryMode)); Raise(nameof(IsShowingAll)); } } }
    public bool LibraryMode => !PhoneMode;
    public bool PhoneLoading { get => _phoneLoading; set => Set(ref _phoneLoading, value); }
    public string PhoneStatus { get => _phoneStatus; set => Set(ref _phoneStatus, value); }
    public bool HasPhones => Phones.Count > 0;

    public void RefreshPhones()
    {
        Phones.Clear();
        foreach (var p in PhoneService.List())
            Phones.Add(new PhoneRowVM(p, new RelayCommand(() => _ = OpenPhoneAsync(p))));
        Raise(nameof(HasPhones));
    }

    async Task OpenPhoneAsync(PhoneInfo info)
    {
        PhoneMode = true;
        PhoneLoading = true;
        _phoneFiles = new();
        ClearSelection();
        ApplyFilters();
        PhoneStatus = $"Connecting to {info.Name}…";
        try
        {
            await _phone.ConnectAsync(info);
            var progress = new Progress<int>(n => PhoneStatus = $"Found {n:N0} photos and videos…");
            _phoneFiles = await _phone.ListMediaAsync(progress, CancellationToken.None);
            PhoneStatus = $"{info.Name}: {_phoneFiles.Count:N0} photos and videos";
            UpdatePhoneMatches();
        }
        catch (Exception e)
        {
            PhoneStatus = $"Couldn't read {info.Name}: {e.Message} Unlock the phone, tap “Trust”/“Allow”, then try again.";
        }
        finally
        {
            PhoneLoading = false;
            ApplyFilters();
        }
    }

    void ClosePhone()
    {
        PhoneMode = false;
        _phoneFiles = new();
        foreach (var key in _tiles.Keys.Where(k => k.StartsWith("phone:")).ToList()) { _tiles.Remove(key); _selected.Remove(key); }
        ApplyFilters();
    }

    TileVM PhoneTile(PhoneFile f)
    {
        var id = "phone:" + f.DevicePath;
        if (!_tiles.TryGetValue(id, out var tile)) _tiles[id] = tile = new TileVM(f);
        return tile;
    }

    void UpdatePhoneMatches()
    {
        if (_phoneFiles.Count == 0) return;
        var pcIndex = new MatchIndex<MediaFile>(_pc);
        var driveIndex = new MatchIndex<MediaFile>(_drive);
        foreach (var f in _phoneFiles)
        {
            var tile = PhoneTile(f);
            tile.OnPc = pcIndex.Find(f) is not null;
            tile.OnDrive = driveIndex.Find(f) is not null;
        }
    }

    public Task<BitmapSource?> PhoneThumbnailAsync(PhoneFile f) => _phone.ThumbnailAsync(f.DevicePath);

    async Task CopyPhoneFilesAsync(List<PhoneFile> todo, bool toDrive)
    {
        if (Busy) return;
        if (todo.Count == 0) { ShowBanner(toDrive ? "Nothing to copy: these are already on the drive." : "Nothing to copy: these are already on the PC."); return; }
        var root = toDrive ? DriveFolder : PcFolder;
        if (root is null) { ChooseDriveFolder(null); return; }
        if (!Directory.Exists(root)) { ShowBanner($"{root} isn't available.", true); return; }

        var ct = BeginActivity(toDrive ? "Copying from phone to drive" : "Copying from phone to PC");
        int done = 0, failed = 0;
        string? firstError = null;
        try
        {
            foreach (var f in todo)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var dest = await FileOps.SafeWriteAsync(s => _phone.DownloadAsync(f.DevicePath, s),
                        TargetFolder(root, f.Date), f.Name, f.Date);
                    var meta = MediaScanner.ReadMetadata(dest);
                    var file = new MediaFile(dest, new FileInfo(dest).Length, File.GetLastWriteTime(dest), meta.Captured ?? f.Date, meta.Width, meta.Height, meta.Duration);
                    (toDrive ? _drive : _pc).Add(file);
                    var tile = PhoneTile(f);
                    if (toDrive) tile.OnDrive = true; else tile.OnPc = true;
                    done++;
                }
                catch (Exception e) { failed++; firstError ??= $"{f.Name}: {e.Message}"; }
                ActivityProgress = (double)(done + failed) / todo.Count;
                ActivityText = $"Copying from phone: {done + failed} of {todo.Count}";
            }
        }
        finally { EndActivity(); }
        await RematchAsync();
        ShowBanner(failed == 0 ? $"Copied {done:N0} from the phone at original quality." : $"Copied {done:N0}. {failed} failed: {firstError}", failed > 0);
    }

    /// <summary>"Save to phone": uploads PC/drive copies of the selected items to the connected phone.</summary>
    public async Task SaveToPhoneAsync(List<CompareItem> items)
    {
        if (Busy) return;
        if (PhoneMode) { ShowBanner("These photos are already on the phone."); return; }
        if (_phone.Connected is null)
        {
            ShowBanner(Phones.Count == 0
                ? "Connect a phone with a USB cable first, then click it under Phones."
                : "Click your phone under Phones to connect it, then come back and use Save to Phone.", true);
            return;
        }
        if (items.Count == 0) { ShowBanner("Select photos to save to the phone first."); return; }
        var ct = BeginActivity($"Saving to {_phone.Connected.Name}");
        int done = 0, failed = 0;
        string? firstError = null;
        try
        {
            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) break;
                var source = item.Pc ?? item.Drive!;
                try { await _phone.UploadAsync(source.Path, _settings.PhoneUploadFolder); done++; }
                catch (Exception e) { failed++; firstError ??= e.Message; if (_phone.IsIPhone) break; }
                ActivityProgress = (double)(done + failed) / items.Count;
            }
        }
        finally { EndActivity(); }
        ShowBanner(failed == 0 ? $"Saved {done:N0} to the phone (folder {_settings.PhoneUploadFolder})." : $"Saved {done:N0}. {firstError}", failed > 0);
    }

    // ───────────────────────────── Viewer ─────────────────────────────
    public void OpenViewer(TileVM? tile)
    {
        tile ??= _visible.FirstOrDefault(t => _selected.Contains(t.Id)) ?? _visible.FirstOrDefault();
        if (tile is null) return;
        var viewer = new ViewerWindow(this, tile) { Owner = Application.Current.MainWindow };
        viewer.Show();
    }

    public TileVM? Neighbor(TileVM tile, int offset)
    {
        int i = _visible.IndexOf(tile);
        int j = i + offset;
        return i >= 0 && j >= 0 && j < _visible.Count ? _visible[j] : null;
    }

    public void Select(TileVM tile)
    {
        SelectOnly(tile);
        _anchor = tile.Id;
        SelectionChanged();
    }

    // ───────────────────────────── Right-side panel ─────────────────────────────
    CompareItem? _inspected;
    PhoneFile? _inspectedPhone;
    BitmapSource? _preview;
    public CompareItem? Inspected { get => _inspected; set => Set(ref _inspected, value); }
    public BitmapSource? Preview { get => _preview; set => Set(ref _preview, value); }
    public bool ShowSingle => Inspected is not null || _inspectedPhone is not null;
    public bool ShowSummary => !ShowSingle;

    public string InspName { get; private set; } = "";
    public string InspStatus { get; private set; } = "";
    public string InspSize { get; private set; } = "";
    public string InspFormat { get; private set; } = "";
    public string InspPixels { get; private set; } = "";
    public string InspDate { get; private set; } = "";
    public string InspPcText { get; private set; } = "";
    public string InspDriveText { get; private set; } = "";
    public bool InspHasPc { get; private set; }
    public bool InspHasDrive { get; private set; }
    public bool InspCanCopyToDrive { get; private set; }
    public bool InspCanCopyToPc { get; private set; }
    public string InspFlags { get; private set; } = "";
    public bool InspHasDuplicates => DuplicateCopies.Count > 0;
    public string InspDuplicateTitle { get; private set; } = "";
    public string InspDuplicateDetail { get; private set; } = "";

    int _previewToken;

    void UpdateInspector()
    {
        var single = _selected.Count == 1 ? _tiles.GetValueOrDefault(_selected.First()) : null;
        Inspected = single?.Item;
        _inspectedPhone = single?.Phone;
        DuplicateCopies.Clear();
        if (single is not null)
        {
            InspName = single.Title;
            InspSize = single.Size > 0 ? Format.Bytes(single.Size) : "Size unknown";
            InspFormat = Path.GetExtension(single.Title).TrimStart('.').ToUpperInvariant();
            InspDate = Format.Date(single.Date);
            if (single.Item is { } item)
            {
                InspStatus = single.StatusTip;
                InspPixels = Format.Dimensions(item.Width, item.Height) + (item.IsVideo ? "  ·  " + Format.Duration(item.Duration) : "");
                InspHasPc = item.Pc is not null;
                InspHasDrive = item.Drive is not null;
                InspPcText = item.Pc is { } p ? $"{p.Path}\n{Format.Bytes(p.Size)}" : "Not on the PC yet.";
                InspDriveText = item.Drive is { } d ? $"{d.Path}\n{Format.Bytes(d.Size)}" : "Not on the drive yet.";
                InspCanCopyToDrive = item.CanCopyToDrive;
                InspCanCopyToPc = item.CanCopyToPc;
                var flags = FlagsOf(item);
                InspFlags = string.Join("  ·  ", Enum.GetValues<JunkCategory>().Where(c => flags.HasFlag(c.Flag())).Select(c => c.Title()));
                if (_dupOf.TryGetValue(item.Id, out var g))
                {
                    var group = _groups[g];
                    InspDuplicateTitle = $"{group.Title} · {group.ItemIds.Count}";
                    InspDuplicateDetail = group.Detail;
                    foreach (var copy in DuplicatesOf(item))
                        DuplicateCopies.Add(new DuplicateCopyVM(copy, new RelayCommand(() =>
                        {
                            if (_tiles.TryGetValue(copy.Id, out var t)) Select(t);
                        })));
                }
            }
            else if (single.Phone is { } f)
            {
                InspStatus = "On the phone";
                InspPixels = "—";
                InspHasPc = single.OnPc;
                InspHasDrive = single.OnDrive;
                InspPcText = single.OnPc ? "Already on the PC." : "Not on the PC yet.";
                InspDriveText = single.OnDrive ? "Already on the drive." : "Not on the drive yet.";
                InspCanCopyToDrive = !single.OnDrive;
                InspCanCopyToPc = !single.OnPc;
                InspFlags = "";
            }
            var token = ++_previewToken;
            Preview = single.ThumbnailPath is not null ? ThumbnailService.Shared.Cached(ThumbnailService.Key(single.ThumbnailPath, 512)) : null;
            _ = LoadPreviewAsync(single, token);
        }
        RaiseAll();
    }

    async Task LoadPreviewAsync(TileVM tile, int token)
    {
        BitmapSource? image = tile.ThumbnailPath is { } path
            ? await ThumbnailService.Shared.FileAsync(path, 512)
            : tile.Phone is { } f ? await PhoneThumbnailAsync(f) : null;
        if (token == _previewToken && image is not null) Preview = image;
    }

    // Summary (nothing / several selected)
    public string SumTitle { get; private set; } = "";
    public string SumBytes { get; private set; } = "";
    public string SumSubtitle { get; private set; } = "";
    public string SumBoth { get; private set; } = "";
    public string SumPcOnly { get; private set; } = "";
    public string SumDriveOnly { get; private set; } = "";
    public string SumNeedOnDrive { get; private set; } = "";
    public string SumFits { get; private set; } = "";
    public bool SumFitsOk { get; private set; } = true;

    void UpdateSummary()
    {
        if (PhoneMode)
        {
            var files = (_selected.Count > 1 ? _visible.Where(t => _selected.Contains(t.Id)) : _visible).ToList();
            SumTitle = _selected.Count > 1 ? $"{files.Count:N0} selected" : _phone.Connected?.Name ?? "Phone";
            SumBytes = Format.Bytes(files.Sum(t => t.Size));
            SumSubtitle = $"{files.Count:N0} photos and videos";
            SumBoth = $"{files.Count(t => t.OnPc && t.OnDrive):N0} backed up";
            SumPcOnly = $"{files.Count(t => !t.OnPc):N0} not on PC · {Format.Bytes(files.Where(t => !t.OnPc).Sum(t => t.Size))}";
            SumDriveOnly = $"{files.Count(t => !t.OnDrive):N0} not on drive · {Format.Bytes(files.Where(t => !t.OnDrive).Sum(t => t.Size))}";
            Fits(files.Where(t => !t.OnDrive).Sum(t => t.Size));
            return;
        }
        var items = _selected.Count > 1 ? SelectedItems : _visible.Select(t => t.Item!).ToList();
        var s = SizeSummary.Of(items);
        SumTitle = _selected.Count > 1 ? $"{s.Total.Count:N0} selected" : Title;
        SumBytes = Format.Bytes(s.Total.Bytes);
        SumSubtitle = $"{s.Total.Count:N0} items · {Format.DateRange(s.Earliest, s.Latest)}";
        SumBoth = $"{s.Both.Count:N0}  ·  {Format.Bytes(s.Both.Bytes)}";
        SumPcOnly = $"{s.PcOnly.Count:N0}  ·  {Format.Bytes(s.PcOnly.Bytes)}";
        SumDriveOnly = $"{s.DriveOnly.Count:N0}  ·  {Format.Bytes(s.DriveOnly.Bytes)}";
        Fits(s.PcOnly.Bytes);
    }

    void Fits(long needed)
    {
        SumNeedOnDrive = Format.Bytes(needed);
        if (DriveFreeBytes is long free)
        {
            SumFitsOk = needed <= free;
            SumFits = SumFitsOk ? $"{Format.Bytes(free)} free on the drive. Enough space." : $"Only {Format.Bytes(free)} free on the drive. Not enough space.";
        }
        else { SumFitsOk = true; SumFits = "Choose a drive folder to check space."; }
    }

    // Drive storage
    public long? DriveFreeBytes { get; private set; }
    public string DriveStorageFree { get; private set; } = "";
    public string DriveStorageTotal { get; private set; } = "";
    public string DriveStorageUsed { get; private set; } = "";
    public double DriveStorageFraction { get; private set; }
    public string DriveStorageInfo { get; private set; } = "";
    public bool HasDriveStorage { get; private set; }
    public string PcStorageText { get; private set; } = "";

    public void RefreshStorage()
    {
        HasDriveStorage = false;
        DriveFreeBytes = null;
        try
        {
            if (DriveFolder is not null && Directory.Exists(DriveFolder))
            {
                var d = new DriveInfo(Path.GetPathRoot(DriveFolder)!);
                long total = d.TotalSize, free = d.AvailableFreeSpace, used = total - free;
                DriveFreeBytes = free;
                DriveStorageFree = Format.Bytes(free) + " free";
                DriveStorageTotal = "of " + Format.Bytes(total);
                DriveStorageUsed = $"{Format.Bytes(used)} used · {Math.Round(100.0 * used / Math.Max(1, total))}% full";
                DriveStorageFraction = total > 0 ? (double)used / total : 0;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                DriveStorageInfo = $"{label} · {d.DriveFormat}\nFolder: {DriveFolder}\nPhotos & videos here: {_drive.Count:N0} · {Format.Bytes(_drive.Sum(f => f.Size))}"
                                   + (RecycleBin.IsSupported(DriveFolder) ? "" : "\nThis drive has no Recycle Bin, so PhotoBridge will not delete from it.");
                HasDriveStorage = true;
            }
            var pcDrive = new DriveInfo(Path.GetPathRoot(PcFolder)!);
            PcStorageText = $"PC ({pcDrive.Name.TrimEnd('\\')}): {Format.Bytes(pcDrive.AvailableFreeSpace)} free of {Format.Bytes(pcDrive.TotalSize)}";
        }
        catch { }
        RaiseAll();
    }

    static string JunkGlyph(JunkCategory c) => c switch
    {
        JunkCategory.Duplicates => "",
        JunkCategory.Screenshots => "",
        JunkCategory.Documents => "",
        JunkCategory.Messaging => "",
        _ => "",
    };

    static Brush JunkTint(JunkCategory c) => c switch
    {
        JunkCategory.Duplicates => Brushes.Goldenrod,
        JunkCategory.Screenshots => Brushes.Teal,
        JunkCategory.Documents => Brushes.DarkOrange,
        JunkCategory.Messaging => Brushes.SeaGreen,
        _ => Brushes.PaleVioletRed,
    };

    /// <summary>One-line summary of what the app shows, for the CI smoke test.</summary>
    public string SmokeReport() =>
        $"items={_items.Count} both={_items.Count(i => i.Status == MatchStatus.Both)} " +
        $"pcOnly={_items.Count(i => i.Status == MatchStatus.PcOnly)} driveOnly={_items.Count(i => i.Status == MatchStatus.DriveOnly)} " +
        $"visible={_visible.Count} rows={Rows.Count} pcStatus=\"{PcStatus}\" driveStatus=\"{DriveStatus}\" storage={HasDriveStorage}";

    public void Shutdown()
    {
        _activityCts?.Cancel();
        _analysis.Save();
        _cache.Save();
        _phone.Dispose();
    }
}
