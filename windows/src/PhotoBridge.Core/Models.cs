namespace PhotoBridge.Core;

/// <summary>Anything that can be compared: PC files, drive files and phone files.</summary>
public interface IMatchable
{
    string MatchName { get; }
    DateTime? MatchDate { get; }
    int MatchWidth { get; }
    int MatchHeight { get; }
    /// <summary>Exact byte size, 0 when unknown.</summary>
    long MatchSize => 0;
}

/// <summary>A photo or video file on the PC or on the external drive.</summary>
public sealed record MediaFile(
    string Path,
    long Size,
    DateTime Modified,
    DateTime? Captured,
    int Width,
    int Height,
    double Duration) : IMatchable
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsVideo => MediaTypes.IsVideo(Path);
    public string MatchName => Name;
    public DateTime? MatchDate => Captured;
    public int MatchWidth => Width;
    public int MatchHeight => Height;
    public long MatchSize => Size;
}

public enum MatchStatus { Both, PcOnly, DriveOnly }

public enum CompareFilter { All, Both, PcOnly, DriveOnly }

public enum MediaFilter { All, Photos, Videos }

public enum SortOrder { Newest, Oldest, Name, Size }

/// <summary>One row of the comparison: a PC file, a drive file, or both when they are the same photo.</summary>
public sealed class CompareItem
{
    public CompareItem(MediaFile? pc, MediaFile? drive)
    {
        if (pc is null && drive is null) throw new ArgumentException("An item needs at least one file.");
        Pc = pc;
        Drive = drive;
        Id = pc is not null ? "pc:" + pc.Path : "drive:" + drive!.Path;
    }

    public string Id { get; }
    public MediaFile? Pc { get; set; }
    public MediaFile? Drive { get; set; }

    public MatchStatus Status => (Pc, Drive) switch
    {
        (not null, not null) => MatchStatus.Both,
        (not null, null) => MatchStatus.PcOnly,
        _ => MatchStatus.DriveOnly,
    };

    public MediaFile Primary => Pc ?? Drive!;
    public string Name => Primary.Name;
    public DateTime? Date => Pc?.Captured ?? Drive?.Captured ?? Primary.Modified;
    public long Size => Drive?.Size ?? Pc?.Size ?? 0;
    public bool IsVideo => Primary.IsVideo;
    public double Duration => Math.Max(Pc?.Duration ?? 0, Drive?.Duration ?? 0);
    public int Width => Primary.Width;
    public int Height => Primary.Height;
    public bool CanCopyToDrive => Pc is not null && Drive is null;
    public bool CanCopyToPc => Drive is not null && Pc is null;

    public bool Matches(CompareFilter f) => f switch
    {
        CompareFilter.All => true,
        CompareFilter.Both => Status == MatchStatus.Both,
        CompareFilter.PcOnly => Status == MatchStatus.PcOnly,
        CompareFilter.DriveOnly => Status == MatchStatus.DriveOnly,
        _ => true,
    };

    public bool Matches(MediaFilter f) => f switch
    {
        MediaFilter.Photos => !IsVideo,
        MediaFilter.Videos => IsVideo,
        _ => true,
    };
}

public static class MediaTypes
{
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".heic", ".heif", ".png", ".tif", ".tiff", ".gif", ".bmp", ".webp", ".avif", ".jxl",
        ".dng", ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".raf", ".orf", ".rw2", ".pef", ".srw", ".raw",
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4", ".m4v", ".3gp", ".3g2", ".avi", ".mts", ".m2ts", ".wmv", ".mkv",
    };

    public static bool IsVideo(string path) => VideoExtensions.Contains(System.IO.Path.GetExtension(path));
    public static bool IsMedia(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return ImageExtensions.Contains(ext) || VideoExtensions.Contains(ext);
    }
}

/// <summary>Count + bytes for a group of files.</summary>
public struct SizeBucket
{
    public int Count;
    public long Bytes;
    public void Add(long b) { Count++; Bytes += b; }
}

public sealed class SizeSummary
{
    public SizeBucket Total, Both, PcOnly, DriveOnly;
    public DateTime? Earliest, Latest;

    public static SizeSummary Of(IEnumerable<CompareItem> items)
    {
        var s = new SizeSummary();
        foreach (var item in items)
        {
            var size = item.Size;
            s.Total.Add(size);
            switch (item.Status)
            {
                case MatchStatus.Both: s.Both.Add(size); break;
                case MatchStatus.PcOnly: s.PcOnly.Add(size); break;
                default: s.DriveOnly.Add(size); break;
            }
            if (item.Date is { } d)
            {
                if (s.Earliest is null || d < s.Earliest) s.Earliest = d;
                if (s.Latest is null || d > s.Latest) s.Latest = d;
            }
        }
        return s;
    }
}

public static class Format
{
    /// <summary>Bytes in the same units Windows Explorer uses (1 KB = 1024 bytes).</summary>
    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "0 KB";
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} bytes" : $"{v:0.#} {units[u]}";
    }

    public static string Date(DateTime? d) => d is { } x ? x.ToString("d MMM yyyy, HH:mm") : "Unknown date";

    public static string DateRange(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return "—";
        var fa = a.Value.ToString("d MMM yyyy");
        var fb = b.Value.ToString("d MMM yyyy");
        return fa == fb ? fa : $"{fa} – {fb}";
    }

    public static string Dimensions(int w, int h) =>
        w > 0 && h > 0 ? $"{w} × {h}  ({w * (double)h / 1_000_000:0.0} MP)" : "—";

    public static string Duration(double seconds)
    {
        if (seconds <= 0) return "";
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    /// <summary>"2024\2024-05" style sub-folder for organizing copies.</summary>
    public static string DateFolder(DateTime d) => System.IO.Path.Combine(d.ToString("yyyy"), d.ToString("yyyy-MM"));
}
