using System.IO;
using System.Windows.Media.Imaging;
using MediaDevices;
using PhotoBridge.Core;

namespace PhotoBridge.App.Services;

public sealed record PhoneInfo(string Id, string Name, string Maker);

/// <summary>A photo/video on a phone. Matching uses name + exact byte size + date (phones rarely expose pixel size).</summary>
public sealed record PhoneFile(string DevicePath, string Name, long Size, DateTime? Date) : IMatchable
{
    public bool IsVideo => MediaTypes.IsVideo(Name);
    public string MatchName => Name;
    public DateTime? MatchDate => Date;
    public int MatchWidth => 0;
    public int MatchHeight => 0;
    public long MatchSize => Size;
}

/// <summary>
/// Phones over USB via Windows Portable Devices (iPhone and Android). Every device call is serialized,
/// because WPD connections are single-threaded.
///
/// SAFETY: reading from the phone never changes it (no delete, no move). Uploading ("Save to phone")
/// only creates new files in a PhotoBridge folder and never replaces existing ones. iPhones are read-only
/// over USB (an Apple limitation), so uploads to an iPhone are refused with a clear message.
/// </summary>
public sealed class PhoneService : IDisposable
{
    readonly SemaphoreSlim _gate = new(1, 1);
    MediaDevice? _device;
    public PhoneInfo? Connected { get; private set; }

    public static List<PhoneInfo> List()
    {
        var list = new List<PhoneInfo>();
        try
        {
            foreach (var d in MediaDevice.GetDevices())
            {
                var name = string.IsNullOrWhiteSpace(d.FriendlyName) ? d.Description : d.FriendlyName;
                list.Add(new PhoneInfo(d.DeviceId, string.IsNullOrWhiteSpace(name) ? "Phone" : name, d.Manufacturer ?? ""));
            }
        }
        catch { }
        return list;
    }

    public bool IsIPhone => Connected is { } c &&
        (c.Maker.Contains("Apple", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("iPhone", StringComparison.OrdinalIgnoreCase));

    public Task ConnectAsync(PhoneInfo phone) => Serial(() =>
    {
        DisconnectUnsafe();
        var device = MediaDevice.GetDevices().FirstOrDefault(d => d.DeviceId == phone.Id)
                     ?? throw new InvalidOperationException("The phone is no longer connected.");
        device.Connect();
        _device = device;
        Connected = phone;
    });

    /// <summary>Lists photos and videos in the phone's camera folders (DCIM), or everywhere if there is no DCIM.</summary>
    public Task<List<PhoneFile>> ListMediaAsync(IProgress<int>? progress, CancellationToken ct) => Serial(() =>
    {
        var device = _device ?? throw new InvalidOperationException("No phone connected.");
        var roots = device.GetDirectories(@"\") ?? Array.Empty<string>();
        var folders = new List<string>();
        foreach (var root in roots)
        {
            var dcim = root.TrimEnd('\\') + @"\DCIM";
            if (device.DirectoryExists(dcim)) folders.Add(dcim);
        }
        if (folders.Count == 0) folders.AddRange(roots);

        var files = new List<PhoneFile>();
        foreach (var folder in folders)
        {
            foreach (var f in device.GetDirectoryInfo(folder).EnumerateFiles("*.*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                if (!MediaTypes.IsMedia(f.Name)) continue;
                files.Add(new PhoneFile(f.FullName, f.Name, (long)f.Length, ValidDate(f.CreationTime) ?? ValidDate(f.LastWriteTime)));
                if (files.Count % 200 == 0) progress?.Report(files.Count);
            }
        }
        return files.OrderByDescending(f => f.Date ?? DateTime.MinValue).ToList();
    });

    static DateTime? ValidDate(object? value) => value is DateTime d && d.Year > 1971 ? d : null;

    public Task<BitmapSource?> ThumbnailAsync(string devicePath) => Serial<BitmapSource?>(() =>
    {
        var device = _device;
        if (device is null) return null;
        try
        {
            using var ms = new MemoryStream();
            device.DownloadThumbnail(devicePath, ms);
            if (ms.Length == 0) return null;
            ms.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = ms;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    });

    /// <summary>Copies the untouched original from the phone into a stream.</summary>
    public Task DownloadAsync(string devicePath, Stream destination) => Serial(() =>
    {
        var device = _device ?? throw new InvalidOperationException("No phone connected.");
        device.DownloadFile(devicePath, destination);
    });

    /// <summary>Uploads a file to the phone without replacing anything. Returns the path on the phone.</summary>
    public Task<string> UploadAsync(string localPath, string relativeFolder) => Serial(() =>
    {
        var device = _device ?? throw new InvalidOperationException("No phone connected.");
        if (IsIPhone)
            throw new InvalidOperationException("iPhones don't allow adding photos over USB. Use iCloud Photos, AirDrop or the Apple Devices app instead.");
        var root = (device.GetDirectories(@"\") ?? Array.Empty<string>()).FirstOrDefault()
                   ?? throw new InvalidOperationException("The phone has no storage available. Unlock it and choose \"File transfer\".");
        var folder = root.TrimEnd('\\') + "\\" + relativeFolder.Trim('\\');
        if (!device.DirectoryExists(folder)) device.CreateDirectory(folder);

        var name = Path.GetFileName(localPath);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var target = folder + "\\" + name;
        for (int n = 1; device.FileExists(target); n++) target = $"{folder}\\{stem} ({n}){ext}";

        using var input = File.OpenRead(localPath);
        device.UploadFile(input, target);
        return target;
    });

    async Task Serial(Action work)
    {
        await _gate.WaitAsync();
        try { await Task.Run(work); }
        finally { _gate.Release(); }
    }

    async Task<T> Serial<T>(Func<T> work)
    {
        await _gate.WaitAsync();
        try { return await Task.Run(work); }
        finally { _gate.Release(); }
    }

    void DisconnectUnsafe()
    {
        try { _device?.Disconnect(); } catch { }
        try { _device?.Dispose(); } catch { }
        _device = null;
        Connected = null;
    }

    public void Dispose() => DisconnectUnsafe();
}
