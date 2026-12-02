using System.IO;
using System.Text.Json;
using PhotoBridge.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PhotoBridge.App.Services;

/// <summary>
/// On-device checks for "Bills &amp; Documents" (Windows OCR: lots of printed text) and
/// "Blurry &amp; Low Quality" (sharpness estimate). Nothing leaves the PC. Results are cached.
/// </summary>
public sealed class AnalysisService
{
    readonly string _file = Path.Combine(Settings.DataFolder, "analysis.json");
    readonly Dictionary<string, JunkFlags> _results;
    readonly object _lock = new();
    readonly OcrEngine? _ocr = TryCreateOcr();

    public AnalysisService()
    {
        try
        {
            _results = File.Exists(_file)
                ? JsonSerializer.Deserialize<Dictionary<string, JunkFlags>>(File.ReadAllText(_file)) ?? new()
                : new();
        }
        catch { _results = new(); }
    }

    static OcrEngine? TryCreateOcr()
    {
        try { return OcrEngine.TryCreateFromUserProfileLanguages(); }
        catch { return null; }
    }

    public static string Key(MediaFile f) => $"{f.Path}|{f.Size}|{f.Modified.Ticks}";

    public JunkFlags? Cached(MediaFile f)
    {
        lock (_lock) return _results.TryGetValue(Key(f), out var r) ? r : null;
    }

    public async Task<JunkFlags> AnalyzeAsync(MediaFile f)
    {
        if (Cached(f) is { } hit) return hit;
        var flags = JunkFlags.Analyzed;
        if (!f.IsVideo)
        {
            var thumb = await ThumbnailService.Shared.FileAsync(f.Path, 256);
            if (thumb is not null && Pixels.Gray(thumb) is { } g)
            {
                var (variance, mean) = JunkRules.Sharpness(g.Gray, g.Width, g.Height, g.Stride);
                if (JunkRules.IsLowQuality(variance, mean)) flags |= JunkFlags.LowQuality;
            }
            if (await CountWordsAsync(f.Path) >= 25) flags |= JunkFlags.Document;
        }
        lock (_lock) _results[Key(f)] = flags;
        return flags;
    }

    async Task<int> CountWordsAsync(string path)
    {
        if (_ocr is null) return 0;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            uint max = OcrEngine.MaxImageDimension;
            double scale = Math.Min(1.0, (double)max / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
                ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale),
            };
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            var result = await _ocr.RecognizeAsync(bitmap);
            return result.Lines.Sum(l => l.Words.Count);
        }
        catch { return 0; }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.DataFolder);
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_results);
            File.WriteAllText(_file, json);
        }
        catch { }
    }

    public void Clear()
    {
        lock (_lock) _results.Clear();
        try { if (File.Exists(_file)) File.Delete(_file); } catch { }
    }
}
