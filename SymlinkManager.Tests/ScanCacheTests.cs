using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class ScanCacheTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm7-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;

    public ScanCacheTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        File.WriteAllText(Path.Combine(_src, "f.txt"), "x");
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    private FileSystemService Make(TimeSpan? ttl) => new(_src, _lib, ttl);
    private int Count(FileSystemService fs) => fs.List("source", "").Entries.Single(e => e.Name == "f.txt").LinkCount!.Value;
    // A link created behind the app's back (not through the service).
    private void ExternalLink(string name) =>
        File.CreateSymbolicLink(Path.Combine(_lib, "cat", name), Path.Combine("..", "..", "source", "f.txt"));

    [Fact]
    public void NoTtl_AlwaysScansFresh()
    {
        var fs = Make(null);
        Assert.Equal(0, Count(fs));
        ExternalLink("a");
        Assert.Equal(1, Count(fs));
    }

    [Fact]
    public void WithTtl_ServesCachedResult_UntilExpired()
    {
        var fs = Make(TimeSpan.FromHours(1));
        Assert.Equal(0, Count(fs));
        ExternalLink("a");
        Assert.Equal(0, Count(fs)); // cached, doesn't see the outside change
    }

    [Fact]
    public void WithTtl_CreateLink_IsVisibleImmediately()
    {
        var fs = Make(TimeSpan.FromHours(1));
        Assert.Equal(0, Count(fs));
        fs.CreateLink("f.txt", "cat", "mine");
        Assert.Equal(1, Count(fs));
        Assert.Single(fs.GetSourceLinks("f.txt"));
    }

    [Fact]
    public void WithTtl_StaleCache_IsRefreshedInTheBackground()
    {
        var fs = Make(TimeSpan.FromMilliseconds(50));
        Assert.Equal(0, Count(fs));
        ExternalLink("a");
        Thread.Sleep(120);
        Count(fs); // stale: served from cache, kicks off a background refresh
        for (var i = 0; i < 50 && Count(fs) != 1; i++) Thread.Sleep(100);
        Assert.Equal(1, Count(fs));
    }

    [Fact]
    public void WithTtl_Replace_UsesFreshScan_AndRepointsOutsideLinks()
    {
        var fs = Make(TimeSpan.FromHours(1));
        Assert.Equal(0, Count(fs));                 // prime the cache with no links
        fs.CreateLink("f.txt", "cat", "mine");
        ExternalLink("outside");                    // cache doesn't know about this one
        fs.Replace("cat/mine");

        Assert.True(File.Exists(Path.Combine(_lib, "cat", "mine")));
        Assert.Null(new FileInfo(Path.Combine(_lib, "cat", "mine")).LinkTarget);
        Assert.False(File.Exists(Path.Combine(_src, "f.txt")));
        // The outside link was found by the fresh scan and now resolves to the moved file.
        Assert.True(File.Exists(Path.Combine(_lib, "cat", "outside")));
    }

    [Fact]
    public void WithTtl_Replace_UpdatesCacheForSourceView()
    {
        var fs = Make(TimeSpan.FromHours(1));
        File.WriteAllText(Path.Combine(_src, "g.txt"), "x");
        fs.CreateLink("f.txt", "cat", "a");
        fs.CreateLink("g.txt", "cat", "b");
        fs.Replace("cat/a");
        var entries = fs.List("source", "").Entries;
        Assert.DoesNotContain(entries, e => e.Name == "f.txt");
        Assert.Equal(1, entries.Single(e => e.Name == "g.txt").LinkCount);
    }

    [Fact]
    public void WarmUp_DoesNotThrow_AndIsNoopWithoutTtl()
    {
        Make(null).WarmUp();
        var fs = Make(TimeSpan.FromHours(1));
        fs.WarmUp();
        Assert.Equal(0, Count(fs));
    }
}
