using System.Collections.Concurrent;
using System.Text.Json;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using MDirectory = MetadataExtractor.Directory;

namespace PhotoBridge.Core;

public readonly record struct ScanProgress(string Message, double? Fraction);

public readonly record struct MediaMeta(DateTime? Captured, int Width, int Height, double Duration);

/// <summary>
/// Finds photos and videos in a folder and reads only their headers (pixel size, capture date, length).
/// Results are cached by path + size + modified time, so rescans only read new or changed files.
/// Read-only: never modifies anything it scans.
/// </summary>
public static class MediaScanner
{
    public static async Task<List<MediaFile>> ScanAsync(string root, MetadataCache cache,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            if (!System.IO.Directory.Exists(root)) throw new DirectoryNotFoundException($"Can't find {root}. Is the drive connected?");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            };
            var candidates = new List<FileInfo>();
            foreach (var path in System.IO.Directory.EnumerateFiles(root, "*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (!MediaTypes.IsMedia(path)) continue;
                var name = Path.GetFileName(path);
                if (name.StartsWith("._") || name.StartsWith(".photobridge-")) continue;
                candidates.Add(new FileInfo(path));
                if (candidates.Count % 1000 == 0) progress?.Report(new($"Found {candidates.Count:N0} files…", null));
            }

            var results = new MediaFile?[candidates.Count];
            int done = 0;
            Parallel.For(0, candidates.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) }, i =>
            {
                var fi = candidates[i];
                long size;
                DateTime modified;
                try { size = fi.Length; modified = fi.LastWriteTime; }
                catch { return; }
                var meta = cache.TryGet(fi.FullName, size, modified) ?? cache.Put(fi.FullName, size, modified, ReadMetadata(fi.FullName));
                results[i] = new MediaFile(fi.FullName, size, modified, meta.Captured, meta.Width, meta.Height, meta.Duration);
                var n = Interlocked.Increment(ref done);
                if (n % 50 == 0 || n == candidates.Count)
                    progress?.Report(new($"Reading {n:N0} of {candidates.Count:N0}…", (double)n / candidates.Count));
            });
            cache.Save();
            return results.Where(r => r is not null).Select(r => r!).ToList();
        }, ct);
    }

    /// <summary>Reads capture date, pixel size and video length from the file header. Never throws.</summary>
    public static MediaMeta ReadMetadata(string path)
    {
        try
        {
            IReadOnlyList<MDirectory> dirs = ImageMetadataReader.ReadMetadata(path);
            DateTime? captured = null;
            int w = 0, h = 0;
            double duration = 0;

            var sub = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            if (sub is not null)
            {
                if (sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt) ||
                    sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out dt))
                    captured = dt;
                if (sub.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out var ew) &&
                    sub.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out var eh) && ew > 0 && eh > 0)
                { w = ew; h = eh; }
            }
            if (captured is null)
            {
                var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
                if (ifd0 is not null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt0)) captured = dt0;
            }

            var movie = dirs.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
            if (movie is not null)
            {
                if (captured is null && movie.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var created)
                    && created.Year > 1970)
                    captured = DateTime.SpecifyKind(created, DateTimeKind.Utc).ToLocalTime();
                var d = movie.GetObject(QuickTimeMovieHeaderDirectory.TagDuration);
                duration = d switch
                {
                    TimeSpan ts => ts.TotalSeconds,
                    _ => 0,
                };
                foreach (var track in dirs.OfType<QuickTimeTrackHeaderDirectory>())
                {
                    if (track.TryGetInt32(QuickTimeTrackHeaderDirectory.TagWidth, out var tw) &&
                        track.TryGetInt32(QuickTimeTrackHeaderDirectory.TagHeight, out var th) && tw > 0 && th > 0)
                    { w = tw; h = th; break; }
                }
            }

            if (w == 0 || h == 0)
            {
                // Generic fallback: the first "Image Width"/"Image Height" pair in any directory (JPEG, PNG, HEIF…).
                foreach (var dir in dirs)
                {
                    int? tw = null, th = null;
                    foreach (var tag in dir.Tags)
                    {
                        if (tag.Name == "Image Width" && dir.TryGetInt32(tag.Type, out var v1)) tw = v1;
                        else if (tag.Name == "Image Height" && dir.TryGetInt32(tag.Type, out var v2)) th = v2;
                    }
                    if (tw > 0 && th > 0) { w = tw.Value; h = th.Value; break; }
                }
            }
            return new MediaMeta(captured, w, h, duration);
        }
        catch
        {
            return new MediaMeta(null, 0, 0, 0);
        }
    }
}

/// <summary>Thread-safe on-disk cache of file metadata (in %LOCALAPPDATA%\PhotoBridge).</summary>
public sealed class MetadataCache
{
    public sealed record Entry(long Size, long ModifiedTicks, long? CapturedTicks, int Width, int Height, double Duration);

    readonly string _file;
    readonly ConcurrentDictionary<string, Entry> _entries;

    public MetadataCache(string file)
    {
        _file = file;
        try
        {
            _entries = File.Exists(file)
                ? new(JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)) ?? new(), StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch { _entries = new(StringComparer.OrdinalIgnoreCase); }
    }

    public MediaMeta? TryGet(string path, long size, DateTime modified)
    {
        if (_entries.TryGetValue(path, out var e) && e.Size == size && e.ModifiedTicks == modified.Ticks)
            return new MediaMeta(e.CapturedTicks is long t ? new DateTime(t) : null, e.Width, e.Height, e.Duration);
        return null;
    }

    public MediaMeta Put(string path, long size, DateTime modified, MediaMeta m)
    {
        _entries[path] = new Entry(size, modified.Ticks, m.Captured?.Ticks, m.Width, m.Height, m.Duration);
        return m;
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_entries));
            File.Move(tmp, _file, overwrite: true);   // our own cache file only
        }
        catch { /* cache is optional */ }
    }

    public void Clear()
    {
        _entries.Clear();
        try { if (File.Exists(_file)) File.Delete(_file); } catch { }
    }
}
