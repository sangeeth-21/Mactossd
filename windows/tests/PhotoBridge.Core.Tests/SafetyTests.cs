using PhotoBridge.Core;

namespace PhotoBridge.Core.Tests;

public class MatcherTests
{
    static readonly DateTime T0 = new(2023, 11, 14, 22, 13, 20);
    static MediaFile F(string name, DateTime? d, int w = 4032, int h = 3024) => new(@"C:\x\" + name, 0, T0, d, w, h, 0);
    static int Both(MediaFile[] pc, MediaFile[] drive) => Matcher.Match(pc, drive).Count(i => i.Status == MatchStatus.Both);

    [Fact] public void SamePhotoDifferentFormat() => Assert.Equal(1, Both([F("IMG_1234.HEIC", T0)], [F("IMG_1234.jpg", T0)]));
    [Fact] public void RotatedDimensions() => Assert.Equal(1, Both([F("IMG_1.HEIC", T0)], [F("IMG_1.HEIC", T0, 3024, 4032)]));
    [Fact] public void RecycledNameDifferentYearIsNotMatched() => Assert.Equal(0, Both([F("IMG_0001.HEIC", T0)], [F("IMG_0001.HEIC", T0.AddDays(400))]));
    [Fact] public void DifferentSizeAndTimeIsNotMatched() => Assert.Equal(0, Both([F("IMG_5.JPG", T0)], [F("IMG_5.JPG", T0.AddSeconds(50), 1200, 900)]));
    [Fact] public void NoEvidenceIsNotMatched() => Assert.Equal(0, Both([F("A.png", null, 0, 0)], [F("A.png", null, 0, 0)]));
    [Fact] public void TimeZoneShift() => Assert.Equal(1, Both([F("IMG_9.HEIC", T0)], [F("IMG_9.HEIC", T0.AddHours(5.5))]));
    [Fact] public void CopySuffix() => Assert.Equal(1, Both([F("IMG_3.HEIC", T0)], [F("IMG_3 (1).HEIC", T0)]));
    [Fact] public void RenamedUniqueMoment() => Assert.Equal(1, Both([F("IMG_8.HEIC", T0)], [F("holiday.heic", T0)]));
    [Fact] public void SameNameAndExactSizeMatchesEvenWithoutDates() =>
        Assert.True(Matcher.IsConfirmedMatch(new MediaFile(@"C:\a\IMG_7.JPG", 2_345_678, T0, null, 0, 0, 0),
                                             new MediaFile(@"D:\b\IMG_7.JPG", 2_345_678, T0, null, 0, 0, 0)));
    [Fact] public void BurstIsAmbiguous() => Assert.Equal(0, Both([F("IMG_10.HEIC", T0), F("IMG_11.HEIC", T0)], [F("a.heic", T0), F("b.heic", T0)]));
}

public class FileSafetyTests
{
    [Fact]
    public async Task CopyNeverOverwritesAndKeepsSource()
    {
        var dir = Directory.CreateTempSubdirectory("pb-test-").FullName;
        var src = Path.Combine(dir, "src", "IMG_1.jpg");
        var dst = Path.Combine(dir, "dst");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        Directory.CreateDirectory(dst);
        File.WriteAllText(src, "new photo");
        File.WriteAllText(Path.Combine(dst, "IMG_1.jpg"), "existing photo");

        var result = await FileOps.SafeCopyAsync(src, dst, null);

        Assert.Equal("existing photo", File.ReadAllText(Path.Combine(dst, "IMG_1.jpg")));   // untouched
        Assert.Equal(Path.Combine(dst, "IMG_1 (1).jpg"), result);
        Assert.Equal("new photo", File.ReadAllText(result));
        Assert.True(File.Exists(src));                                                       // source kept
        Assert.Empty(Directory.GetFiles(dst, ".photobridge-*"));                              // no temp left
    }

    [Fact]
    public void DuplicatesOnlyOnStrongEvidence()
    {
        var dir = Directory.CreateTempSubdirectory("pb-dup-").FullName;
        string Write(string name, string content) { var p = Path.Combine(dir, name); File.WriteAllText(p, content); return p; }
        var t = new DateTime(2024, 1, 1, 10, 0, 0);
        MediaFile M(string p, DateTime? d) => new(p, new FileInfo(p).Length, t, d, 100, 100, 0);

        var a = M(Write("holiday.png", "same-bytes"), null);
        var b = M(Write("copy.png", "same-bytes"), null);              // exact copy
        var c = M(Write("IMG_8001.png", "burst-one"), t);
        var d = M(Write("IMG_8002.png", "burst-two"), t);              // burst: different names, same second
        var e = M(Write("other.png", "diff-bytes"), null);             // same size as a/b, different bytes

        var items = new[] { a, b, c, d, e }.Select(f => new CompareItem(null, f)).ToList();
        var groups = DuplicateFinder.Find(items, null, default);

        Assert.Single(groups);
        Assert.Equal(DuplicateReason.ExactCopy, groups[0].Reason);
        Assert.Equal(2, groups[0].ItemIds.Count);
    }
}
