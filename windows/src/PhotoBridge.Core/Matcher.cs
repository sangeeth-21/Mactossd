using System.Text.RegularExpressions;

namespace PhotoBridge.Core;

/// <summary>
/// Pairs PC files with drive files in O(n) using hash indexes — the same rules as the Mac version.
///
/// SAFETY RULE: a pair is only made when the evidence agrees. A doubtful pair stays unmatched
/// (shown as "Only on PC" + "Only on Drive"), never matched wrongly — a wrong match could make a photo
/// look backed up when it isn't.
///  1. Same file-name stem (case-insensitive, ignoring extension and " (1)" copy suffixes, so
///     IMG_1234.HEIC matches IMG_1234.jpg), AND no contradiction (pixel sizes agree unless capture times
///     agree to the second; capture times agree when both known, allowing whole time-zone offsets), AND
///     at least one positive confirmation (equal pixel size or agreeing capture time).
///  2. Renamed files: identical capture second AND pixel size, only when exactly one candidate exists.
/// </summary>
public static partial class Matcher
{
    [GeneratedRegex(@" \(\d+\)$")]
    private static partial Regex CopySuffix();

    public static string Stem(string fileName)
    {
        var s = System.IO.Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        return s.EndsWith(')') ? CopySuffix().Replace(s, "") : s;
    }

    public static string? MomentKey(DateTime? date, int w, int h)
    {
        if (date is null || w <= 0 || h <= 0) return null;
        var seconds = (long)(date.Value - DateTime.UnixEpoch).TotalSeconds;
        return $"{seconds}|{Math.Max(w, h)}x{Math.Min(w, h)}";
    }

    public enum DateAgreement { Unknown, Exact, ZoneShift, Conflict }

    public static DateAgreement CompareDates(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return DateAgreement.Unknown;
        var d = Math.Abs((a.Value - b.Value).TotalSeconds);
        if (d <= 2) return DateAgreement.Exact;
        if (d <= 14 * 3600 + 2)
        {
            var r = d % 900;
            if (r <= 2 || r >= 898) return DateAgreement.ZoneShift;
        }
        return DateAgreement.Conflict;
    }

    static bool SameDimensions(int w1, int h1, int w2, int h2) =>
        Math.Max(w1, h1) == Math.Max(w2, h2) && Math.Min(w1, h1) == Math.Min(w2, h2);

    public static bool IsConfirmedMatch(IMatchable a, IMatchable b)
    {
        // Same name stem (checked by the caller) + identical byte size = the same file.
        if (a.MatchSize > 0 && a.MatchSize == b.MatchSize) return true;
        bool? dims = a.MatchWidth > 0 && b.MatchWidth > 0
            ? SameDimensions(a.MatchWidth, a.MatchHeight, b.MatchWidth, b.MatchHeight)
            : null;
        var dates = CompareDates(a.MatchDate, b.MatchDate);
        if (dates == DateAgreement.Conflict) return false;
        if (dims == false && dates != DateAgreement.Exact) return false;
        return dims == true || dates is DateAgreement.Exact or DateAgreement.ZoneShift;
    }

    public static List<CompareItem> Match(IReadOnlyList<MediaFile> pc, IReadOnlyList<MediaFile> drive)
    {
        var byStem = new Dictionary<string, List<int>>(pc.Count);
        var byMoment = new Dictionary<string, List<int>>();
        for (int i = 0; i < pc.Count; i++)
        {
            Add(byStem, Stem(pc[i].Name), i);
            if (MomentKey(pc[i].Captured, pc[i].Width, pc[i].Height) is { } k) Add(byMoment, k, i);
        }
        var drivePerMoment = new Dictionary<string, int>();
        foreach (var f in drive)
            if (MomentKey(f.Captured, f.Width, f.Height) is { } k)
                drivePerMoment[k] = drivePerMoment.GetValueOrDefault(k) + 1;

        var used = new bool[pc.Count];
        var items = new List<CompareItem>(pc.Count + drive.Count);
        foreach (var file in drive)
        {
            int? chosen = null;
            if (byStem.TryGetValue(Stem(file.Name), out var candidates))
                chosen = Best(candidates, file, pc, used);
            if (chosen is null && MomentKey(file.Captured, file.Width, file.Height) is { } mk
                && drivePerMoment.GetValueOrDefault(mk) == 1 && byMoment.TryGetValue(mk, out var mc)
                && mc.Count == 1 && !used[mc[0]])
                chosen = mc[0];

            if (chosen is int c)
            {
                used[c] = true;
                items.Add(new CompareItem(pc[c], file));
            }
            else items.Add(new CompareItem(null, file));
        }
        for (int i = 0; i < pc.Count; i++)
            if (!used[i]) items.Add(new CompareItem(pc[i], null));
        return items;
    }

    static int? Best(List<int> candidates, MediaFile file, IReadOnlyList<MediaFile> pc, bool[] used)
    {
        int? best = null;
        double bestScore = double.MaxValue;
        foreach (var i in candidates)
        {
            if (used[i]) continue;
            var p = pc[i];
            if (!IsConfirmedMatch(p, file)) continue;
            bool dimsEqual = p.Width > 0 && file.Width > 0 && SameDimensions(p.Width, p.Height, file.Width, file.Height);
            double delta = p.Captured is { } a && file.Captured is { } b ? Math.Abs((a - b).TotalSeconds) : 1e9;
            double score = (dimsEqual ? 0 : 1e10) + delta;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    static void Add(Dictionary<string, List<int>> d, string k, int i)
    {
        if (!d.TryGetValue(k, out var list)) d[k] = list = new List<int>(1);
        list.Add(i);
    }
}

/// <summary>Fast "is this already there?" lookups using the same strict rules (used for phones).</summary>
public sealed class MatchIndex<T> where T : IMatchable
{
    readonly List<T> _items;
    readonly Dictionary<string, List<int>> _byStem = new();
    readonly Dictionary<string, List<int>> _byMoment = new();

    public MatchIndex(IEnumerable<T> items)
    {
        _items = items.ToList();
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            Add(_byStem, Matcher.Stem(it.MatchName), i);
            if (Matcher.MomentKey(it.MatchDate, it.MatchWidth, it.MatchHeight) is { } k) Add(_byMoment, k, i);
        }
    }

    public T? Find(IMatchable x)
    {
        if (_byStem.TryGetValue(Matcher.Stem(x.MatchName), out var c))
            foreach (var i in c)
                if (Matcher.IsConfirmedMatch(_items[i], x)) return _items[i];
        if (Matcher.MomentKey(x.MatchDate, x.MatchWidth, x.MatchHeight) is { } k
            && _byMoment.TryGetValue(k, out var m) && m.Count == 1)
            return _items[m[0]];
        return default;
    }

    static void Add(Dictionary<string, List<int>> d, string k, int i)
    {
        if (!d.TryGetValue(k, out var list)) d[k] = list = new List<int>(1);
        list.Add(i);
    }
}
