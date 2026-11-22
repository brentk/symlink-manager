using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class InfoTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm11-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public InfoTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(Path.Combine(_src, "dir", "deep")); Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        File.WriteAllText(Path.Combine(_src, "f.txt"), "12345");
        File.WriteAllText(Path.Combine(_src, "dir", "a.bin"), "abc");
        File.WriteAllText(Path.Combine(_src, "dir", "deep", "b.bin"), "defg");
        File.CreateSymbolicLink(Path.Combine(_lib, "cat", "l"), "../../source/f.txt");
        File.CreateSymbolicLink(Path.Combine(_lib, "cat", "broken"), "../../source/missing");
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    [Fact]
    public void SourceFile_ReportsSizeTimesAndLinksToIt()
    {
        var i = _fs.Info("source", "f.txt");
        Assert.False(i.IsDirectory); Assert.False(i.IsSymlink); Assert.Equal(5, i.Size);
        Assert.Equal(Path.Combine(_src, "f.txt"), i.FullPath);
        Assert.NotNull(i.Modified);
        Assert.Equal("cat/l", Assert.Single(i.LinkedFrom!));
    }

    [Fact]
    public void LibrarySymlink_ReportsTarget_AndBrokenOnesAreFlagged()
    {
        var ok = _fs.Info("library", "cat/l");
        Assert.True(ok.IsSymlink); Assert.True(ok.TargetExists); Assert.Equal(Path.Combine(_src, "f.txt"), ok.TargetFullPath);
        var bad = _fs.Info("library", "cat/broken");
        Assert.True(bad.IsSymlink); Assert.False(bad.TargetExists);
    }

    [Fact]
    public void FolderSize_SumsRecursively_AndSkipsSymlinks()
    {
        var s = _fs.GetSize("source", "dir");
        Assert.Equal(7, s.Bytes); Assert.Equal(2, s.Files); Assert.Equal(1, s.Folders); Assert.Equal(0, s.Links);
        var cat = _fs.GetSize("library", "cat"); // only symlinks inside
        Assert.Equal(0, cat.Bytes); Assert.Equal(2, cat.Links);
    }

    [Fact]
    public void RootsAndMissingEntries_AreRejected()
    {
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.Info("source", "")).Status);
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.Info("library", "nope")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.Info("source", "../x")).Status);
    }
}
