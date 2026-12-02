namespace PhotoBridge.Core;

/// <summary>
/// Copying that can never overwrite or lose anything:
/// the data is first written to a hidden temp file that only PhotoBridge owns, then moved to a free name
/// ("name (1).ext" if taken) with a move that refuses to replace an existing file. On failure only the
/// temp file is removed. Sources are never modified, moved or deleted.
/// </summary>
public static class FileOps
{
    static readonly object NameLock = new();
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<string> SafeCopyAsync(string source, string destinationFolder, string? fileName,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationFolder);
        var temp = Path.Combine(destinationFolder, $".photobridge-{Guid.NewGuid():N}.partial");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                await input.CopyToAsync(output, 1 << 20, ct);
            }
            var info = new FileInfo(source);
            return PlaceSafely(temp, destinationFolder, fileName ?? info.Name, info.CreationTime, info.LastWriteTime);
        }
        catch
        {
            TryDeleteOwnTemp(temp);
            throw;
        }
    }

    /// <summary>Writes a stream (e.g. from a phone) the same safe way.</summary>
    public static async Task<string> SafeWriteAsync(Func<Stream, Task> writer, string destinationFolder, string fileName,
        DateTime? fileDate)
    {
        Directory.CreateDirectory(destinationFolder);
        var temp = Path.Combine(destinationFolder, $".photobridge-{Guid.NewGuid():N}.partial");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                await writer(output);
            }
            return PlaceSafely(temp, destinationFolder, fileName, fileDate, fileDate);
        }
        catch
        {
            TryDeleteOwnTemp(temp);
            throw;
        }
    }

    static string PlaceSafely(string temp, string folder, string fileName, DateTime? created, DateTime? modified)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var destination = ReserveUniquePath(folder, fileName);
            try
            {
                File.Move(temp, destination, overwrite: false);   // throws if the name is taken — never replaces
                try
                {
                    if (created is { } c) File.SetCreationTime(destination, c);
                    if (modified is { } m) File.SetLastWriteTime(destination, m);
                }
                catch { /* timestamps are cosmetic */ }
                return destination;
            }
            catch (IOException e) { last = e; }
            finally { Release(destination); }
        }
        TryDeleteOwnTemp(temp);
        throw last ?? new IOException("Could not find a free file name.");
    }

    public static string ReserveUniquePath(string folder, string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        lock (NameLock)
        {
            var candidate = Path.Combine(folder, fileName);
            for (int n = 1; Reserved.Contains(candidate) || File.Exists(candidate) || Directory.Exists(candidate); n++)
                candidate = Path.Combine(folder, $"{stem} ({n}){ext}");
            Reserved.Add(candidate);
            return candidate;
        }
    }

    static void Release(string path) { lock (NameLock) Reserved.Remove(path); }

    /// <summary>Only ever deletes PhotoBridge's own ".photobridge-*.partial" temp files.</summary>
    static void TryDeleteOwnTemp(string temp)
    {
        try
        {
            if (Path.GetFileName(temp).StartsWith(".photobridge-") && temp.EndsWith(".partial") && File.Exists(temp))
                File.Delete(temp);
        }
        catch { }
    }
}
