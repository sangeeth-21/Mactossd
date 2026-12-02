using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PhotoBridge.Core;

[Flags]
public enum JunkFlags
{
    None = 0,
    Screenshot = 1,
    Document = 2,
    Messaging = 4,
    LowQuality = 8,
    Duplicate = 16,
    Analyzed = 128,
}

public enum JunkCategory { Duplicates, Screenshots, Documents, Messaging, LowQuality }

public static class JunkInfo
{
    public static JunkFlags Flag(this JunkCategory c) => c switch
    {
        JunkCategory.Duplicates => JunkFlags.Duplicate,
        JunkCategory.Screenshots => JunkFlags.Screenshot,
        JunkCategory.Documents => JunkFlags.Document,
        JunkCategory.Messaging => JunkFlags.Messaging,
        _ => JunkFlags.LowQuality,
    };

    public static string Title(this JunkCategory c) => c switch
    {
        JunkCategory.Duplicates => "Duplicates",
        JunkCategory.Screenshots => "Screenshots",
        JunkCategory.Documents => "Bills & Documents",
        JunkCategory.Messaging => "Chat & Forwarded",
        _ => "Blurry & Low Quality",
    };

    public static string Detail(this JunkCategory c) => c switch
    {
        JunkCategory.Duplicates => "Same photo saved more than once",
        JunkCategory.Screenshots => "Phone and PC screen captures",
        JunkCategory.Documents => "Receipts, bills, papers, notes",
        JunkCategory.Messaging => "WhatsApp, Telegram & saved images",
        _ => "Dark or blurry shots (estimate)",
    };
}

/// <summary>Instant checks from file names and metadata.</summary>
public static partial class JunkRules
{
    static readonly string[] ScreenshotNames = ["screenshot", "screen shot", "screen_shot", "screencapture", "scr_", "snip_", "capture d", "bildschirmfoto"];

    [GeneratedRegex(@"^((img|vid|pxl)-\d{8}-wa\d+|whatsapp (image|video)|photo_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}|telegram|signal-\d{4}|received_\d+|fb_img_\d+|snapchat-\d+|messenger_creation|inshot_|image_\d{6,})", RegexOptions.IgnoreCase)]
    private static partial Regex Messaging();

    public static JunkFlags FromMetadata(CompareItem item)
    {
        var flags = JunkFlags.None;
        foreach (var f in new[] { item.Pc, item.Drive })
        {
            if (f is null) continue;
            var name = f.Name.ToLowerInvariant();
            if (ScreenshotNames.Any(name.Contains)) flags |= JunkFlags.Screenshot;
            if (Messaging().IsMatch(name)) flags |= JunkFlags.Messaging;
            // Tall PNG without a capture date is almost always a phone screenshot.
            if (Path.GetExtension(name) == ".png" && f.Captured is null && f.Width > 0 && (double)f.Height / f.Width > 1.9)
                flags |= JunkFlags.Screenshot;
        }
        return flags;
    }

    /// <summary>
    /// Sharpness estimate: variance of the Laplacian on a small grayscale image (higher = sharper).
    /// Returns (variance, mean brightness 0–255).
    /// </summary>
    public static (double Variance, double Mean) Sharpness(byte[] gray, int width, int height, int stride)
    {
        if (width < 3 || height < 3) return (double.MaxValue, 128);
        double sum = 0, sumSq = 0, brightness = 0;
        long n = 0;
        for (int y = 1; y < height - 1; y++)
        {
            for (int x = 1; x < width - 1; x++)
            {
                int i = y * stride + x;
                double lap = 4 * gray[i] - gray[i - 1] - gray[i + 1] - gray[i - stride] - gray[i + stride];
                sum += lap;
                sumSq += lap * lap;
                brightness += gray[i];
                n++;
            }
        }
        double mean = sum / n;
        return (sumSq / n - mean * mean, brightness / n);
    }

    /// <summary>Conservative: only clearly blurry or nearly black photos are flagged.</summary>
    public static bool IsLowQuality(double variance, double brightness) => variance < 25 || brightness < 18;
}

public enum DuplicateReason { SameShot = 1, ExactCopy = 2 }

public sealed record DuplicateGroup(int Id, IReadOnlyList<string> ItemIds, DuplicateReason Reason)
{
    public string Title => Reason == DuplicateReason.ExactCopy ? "Exact copies" : "Same photo saved twice";
    public string Detail => Reason == DuplicateReason.ExactCopy
        ? "The files are byte-for-byte identical (SHA-256 checksum)."
        : "Same name, same capture second and same size.";
}

/// <summary>
/// Duplicate groups among comparison items. SAFETY: duplicates become delete candidates, so a group is
/// only formed on strong evidence — identical SHA-256 checksum, or same name + same capture second + same
/// size. Burst shots (different names) are never grouped. When in doubt, nothing is flagged.
/// </summary>
public static class DuplicateFinder
{
    public static List<DuplicateGroup> Find(IReadOnlyList<CompareItem> items, IProgress<double>? progress, CancellationToken ct)
    {
        int n = items.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        var reason = new Dictionary<int, DuplicateReason>();
        int Root(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Join(int a, int b, DuplicateReason r)
        {
            int ra = Root(a), rb = Root(b);
            var merged = (DuplicateReason)Math.Max((int)r, Math.Max((int)reason.GetValueOrDefault(ra, r), (int)reason.GetValueOrDefault(rb, r)));
            if (ra != rb) parent[rb] = ra;
            reason[Root(a)] = merged;
        }

        // 1. Same moment + same name stem.
        var byMoment = new Dictionary<string, List<int>>();
        for (int i = 0; i < n; i++)
            if (Matcher.MomentKey(items[i].Date, items[i].Width, items[i].Height) is { } k)
                (byMoment.TryGetValue(k, out var l) ? l : byMoment[k] = new()).Add(i);
        foreach (var bucket in byMoment.Values.Where(b => b.Count > 1))
            foreach (var same in bucket.GroupBy(i => Matcher.Stem(items[i].Name)).Where(g => g.Count() > 1))
            {
                var list = same.ToList();
                for (int j = 1; j < list.Count; j++) Join(list[0], list[j], DuplicateReason.SameShot);
            }

        // 2. Same byte size + pixel size → SHA-256 checksum. Each physical file is hashed once.
        var files = new List<(int Item, MediaFile File)>();
        for (int i = 0; i < n; i++)
        {
            if (items[i].Pc is { } p) files.Add((i, p));
            if (items[i].Drive is { } d) files.Add((i, d));
        }
        var buckets = files.Where(f => f.File.Size > 0)
            .GroupBy(f => (f.File.Size, f.File.Width, f.File.Height))
            .Where(g => g.Select(x => x.Item).Distinct().Count() > 1)
            .ToList();
        for (int b = 0; b < buckets.Count; b++)
        {
            ct.ThrowIfCancellationRequested();
            var byHash = new Dictionary<string, List<int>>();
            foreach (var (item, file) in buckets[b])
                if (Sha256(file.Path) is { } h)
                    (byHash.TryGetValue(h, out var l) ? l : byHash[h] = new()).Add(item);
            foreach (var same in byHash.Values)
            {
                var distinct = same.Distinct().ToList();
                for (int j = 1; j < distinct.Count; j++) Join(distinct[0], distinct[j], DuplicateReason.ExactCopy);
            }
            progress?.Report((double)(b + 1) / buckets.Count);
        }

        var groups = Enumerable.Range(0, n).GroupBy(Root).Where(g => g.Count() > 1)
            .Select(g => (Ids: g.OrderBy(i => items[i].Date ?? DateTime.MinValue).Select(i => items[i].Id).ToList(),
                          Reason: reason.GetValueOrDefault(g.Key, DuplicateReason.SameShot)))
            .OrderByDescending(g => g.Ids.Count)
            .Select((g, i) => new DuplicateGroup(i, g.Ids, g.Reason))
            .ToList();
        progress?.Report(1);
        return groups;
    }

    public static string? Sha256(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch { return null; }
    }
}
