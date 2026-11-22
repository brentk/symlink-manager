using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class RelatedLinksTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm12-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public RelatedLinksTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(Path.Combine(_src, "show", "s1")); Directory.CreateDirectory(Path.Combine(_lib, "tv", "deep"));
        File.WriteAllText(Path.Combine(_src, "movie.mkv"), "m");
        File.WriteAllText(Path.Combine(_src, "show", "s1", "ep.mkv"), "e");
        File.CreateSymbolicLink(Path.Combine(_lib, "tv", "deep", "movie-link"), "../../../source/movie.mkv");      // source file -> link two levels down
        File.CreateSymbolicLink(Path.Combine(_lib, "tv", "ep-link"), "../../source/show/s1/ep.mkv");                 // item inside a source folder
        File.CreateSymbolicLink(Path.Combine(_lib, "direct"), "../source/movie.mkv");                                 // direct link at library root
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    [Fact]
    public void Root_LinksInsideLibraryFolders_AndLinkedItemsInsideSourceFolders_AreRelated()
    {
        var r = _fs.GetRelatedLinks("", "");
        Assert.Contains(r, p => p.SourcePath == "movie.mkv" && p.LibraryPath == "tv");   // nested link -> library folder row
        Assert.Contains(r, p => p.SourcePath == "show" && p.LibraryPath == "tv");        // source folder containing a linked item
        Assert.DoesNotContain(r, p => p.LibraryPath == "direct");                         // exact pair: the solid line's job
        Assert.Equal(r.Count, r.Select(p => (p.SourcePath, p.LibraryPath)).Distinct().Count());
    }

    [Fact]
    public void InsideLibraryFolder_DirectLinkToNestedSourceItem_IsRelated_ButExactIsNot()
    {
        var r = _fs.GetRelatedLinks("", "tv");
        Assert.Contains(r, p => p.SourcePath == "movie.mkv" && p.LibraryPath == "tv/deep");
        Assert.Contains(r, p => p.SourcePath == "show" && p.LibraryPath == "tv/ep-link");
        Assert.DoesNotContain(r, p => p.LibraryPath == "tv/ep-link" && p.SourcePath == "show/s1/ep.mkv");
    }

    [Fact]
    public void NothingRelated_WhenLinksAreElsewhere() =>
        Assert.Empty(_fs.GetRelatedLinks("show/s1", "tv/deep").Where(p => p.SourcePath == "movie.mkv"));
}
