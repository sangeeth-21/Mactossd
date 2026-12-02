using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoBridge.App.Services;

/// <summary>
/// Thumbnails from the Windows Shell (the same ones Explorer shows: JPEG, PNG, HEIC*, RAW*, videos —
/// *when the Windows codec is installed). Uses Explorer's thumbnail cache, so it's fast.
/// Runs on a small pool of STA threads because some shell thumbnail providers require STA.
/// </summary>
public sealed class ThumbnailService
{
    public static ThumbnailService Shared { get; } = new();

    readonly LruCache<string, BitmapSource> _cache = new(1500);
    readonly StaWorkerPool _pool = new(3);

    public BitmapSource? Cached(string key) => _cache.TryGet(key);

    public static string Key(string path, int px) => $"{px}|{path}";

    public Task<BitmapSource?> FileAsync(string path, int px)
    {
        var key = Key(path, px);
        if (_cache.TryGet(key) is { } hit) return Task.FromResult<BitmapSource?>(hit);
        return _pool.Run(() =>
        {
            var image = ShellImage.Get(path, px);
            if (image is not null) _cache.Set(key, image);
            return image;
        });
    }

    public void Put(string key, BitmapSource image) => _cache.Set(key, image);
}

static class ShellImage
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize { public int cx; public int cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);

    const int BiggerSizeOk = 0x1, ThumbnailOnly = 0x8;

    public static BitmapSource? Get(string path, int px)
    {
        if (!File.Exists(path)) return null;
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            var size = new NativeSize { cx = px, cy = px };
            if (factory.GetImage(size, BiggerSizeOk | ThumbnailOnly, out var hbm) != 0 || hbm == IntPtr.Zero)
                if (factory.GetImage(size, BiggerSizeOk, out hbm) != 0 || hbm == IntPtr.Zero)
                    return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DeleteObject(hbm); }
        }
        catch { return null; }
        finally { if (factory is not null) Marshal.ReleaseComObject(factory); }
    }

    /// <summary>Full-size-ish image for the viewer via WIC (JPEG, PNG, TIFF, HEIC/WebP/RAW with codecs).</summary>
    public static BitmapSource? Decode(string path, int maxPixel)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = maxPixel;
            image.EndInit();
            image.Freeze();
            return ApplyOrientation(image, path);
        }
        catch { return null; }
    }

    /// <summary>Rotates according to the EXIF orientation tag (WIC doesn't do it automatically).</summary>
    static BitmapSource ApplyOrientation(BitmapSource image, string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o)
            {
                double angle = o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
                if (angle != 0)
                {
                    var rotated = new TransformedBitmap(image, new RotateTransform(angle));
                    rotated.Freeze();
                    return rotated;
                }
            }
        }
        catch { }
        return image;
    }
}

/// <summary>Grayscale pixels of a thumbnail, for the sharpness check.</summary>
public static class Pixels
{
    public static (byte[] Gray, int Width, int Height, int Stride)? Gray(BitmapSource source)
    {
        try
        {
            var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
            int w = gray.PixelWidth, h = gray.PixelHeight, stride = (w + 3) & ~3;
            var buffer = new byte[stride * h];
            gray.CopyPixels(buffer, stride, 0);
            return (buffer, w, h, stride);
        }
        catch { return null; }
    }
}

/// <summary>Thread-safe least-recently-used cache.</summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull where TValue : class
{
    readonly int _capacity;
    readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new();
    readonly LinkedList<(TKey Key, TValue Value)> _order = new();
    readonly object _lock = new();

    public LruCache(int capacity) => _capacity = capacity;

    public TValue? TryGet(TKey key)
    {
        lock (_lock)
        {
            if (!_map.TryGetValue(key, out var node)) return null;
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Set(TKey key, TValue value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing)) _order.Remove(existing);
            var node = _order.AddFirst((key, value));
            _map[key] = node;
            while (_map.Count > _capacity && _order.Last is { } last)
            {
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
            }
        }
    }
}

/// <summary>A few background STA threads that run queued work items.</summary>
public sealed class StaWorkerPool
{
    readonly BlockingCollection<Action> _queue = new();

    public StaWorkerPool(int threads)
    {
        for (int i = 0; i < threads; i++)
        {
            var t = new Thread(() => { foreach (var work in _queue.GetConsumingEnumerable()) work(); })
            {
                IsBackground = true,
                Name = $"PhotoBridge thumbnails {i + 1}",
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    public Task<T> Run<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }
}
