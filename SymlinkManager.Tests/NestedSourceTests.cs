using SymlinkManager.Models;
using SymlinkManager.Services;

namespace SymlinkManager.Tests;

/// <summary>Layout: data/{processing (source), type_a, type_b}; library root = data.</summary>
public class NestedSourceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm6-" + Guid.NewGuid().ToString("N"));
    private readonly string _data, _src;
    private readonly FileSystemService _fs;

    public NestedSourceTests()
    {
        _data = Path.Combine(_tmp, "data");
        _src = Path.Combine(_data, "processing");
        Directory.CreateDirectory(_src);
        Directory.CreateDirectory(Path.Combine(_data, "type_a"));
        Directory.CreateDirectory(Path.Combine(_data, "type_b"));
        File.WriteAllText(Path.Combine(_src, "f.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_src, "sub"));
        File.WriteAllText(Path.Combine(_src, "sub", "g.txt"), "x");
        _fs = new FileSystemService(_src, _data);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    [Fact]
    public void LibraryListing_HidesSourceDir_ShowsTypeDirs()
    {
        var names = _fs.List("library", "").Entries.Select(e => e.Name).ToList();
        Assert.Equal(new[] { "type_a", "type_b" }, names);
    }

    [Fact]
    public void LibraryListing_OfSourceDirOrBelow_Is404()
    {
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.List("library", "processing")).Status);
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.List("library", "processing/sub")).Status);
    }

    [Fact]
    public void CreateLink_IntoSourceDir_Is400_AndIntoTypeDir_WorksWithRelativeTarget()
    {
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.CreateLink("f.txt", "processing", "x")).Status);
        _fs.CreateLink("f.txt", "type_a", "l");
        Assert.Equal(Path.Combine("..", "processing", "f.txt"), new FileInfo(Path.Combine(_data, "type_a", "l")).LinkTarget);
        Assert.Equal(1, _fs.List("source", "").Entries.Single(e => e.Name == "f.txt").LinkCount);
    }

    [Fact]
    public void RealSymlinkInsideSource_IsNotCountedAsLibraryLink()
    {
        File.CreateSymbolicLink(Path.Combine(_src, "stray"), "f.txt"); // lives in source, not library
        var root = _fs.List("source", "").Entries;
        Assert.Equal(0, root.Single(e => e.Name == "f.txt").LinkCount);
        Assert.All(root.Where(e => e.IsDirectory), e => Assert.Null(e.ContainsLinks));
        Assert.Empty(_fs.GetSourceLinks("f.txt"));
    }

    [Fact]
    public void LibraryContainsLinks_MarksTypeDir_NotSourceDir()
    {
        Directory.CreateDirectory(Path.Combine(_data, "type_a", "cat"));
        _fs.CreateLink("sub", "type_a/cat", "l");
        var root = _fs.List("library", "").Entries;
        Assert.True(root.Single(e => e.Name == "type_a").ContainsLinks);
        Assert.Null(root.Single(e => e.Name == "type_b").ContainsLinks);
        Assert.DoesNotContain(root, e => e.Name == "processing");
    }

    [Fact]
    public void GetLinks_AndReplace_RejectSourceDirPaths()
    {
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.GetLinks("", "processing")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.Replace("processing/f.txt")).Status);
    }

    [Fact]
    public void ReplaceStillWorks_ForLinksInTypeDirs()
    {
        _fs.CreateLink("f.txt", "type_b", "moved.txt");
        _fs.Replace("type_b/moved.txt");
        Assert.True(File.Exists(Path.Combine(_data, "type_b", "moved.txt")));
        Assert.False(File.Exists(Path.Combine(_src, "f.txt")));
        Assert.Null(new FileInfo(Path.Combine(_data, "type_b", "moved.txt")).LinkTarget);
    }
}
