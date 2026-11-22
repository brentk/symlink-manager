using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class ContainsLinksTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm5-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public ContainsLinksTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(_lib);
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    private void Touch(string rel) { var p = Path.Combine(_src, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }

    [Fact]
    public void Source_DirectoryContainingLinkedDescendant_IsMarked_AtEveryLevel()
    {
        Touch("a/b/c/f.txt"); Touch("plain/g.txt"); Touch("a/other.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        _fs.CreateLink("a/b/c/f.txt", "cat", "l");

        var root = _fs.List("source", "").Entries;
        Assert.True(root.Single(e => e.Name == "a").ContainsLinks);
        Assert.Null(root.Single(e => e.Name == "plain").ContainsLinks);
        Assert.Equal(0, root.Single(e => e.Name == "a").LinkCount); // not linked itself
        var a = _fs.List("source", "a").Entries;
        Assert.True(a.Single(e => e.Name == "b").ContainsLinks);
        Assert.Null(a.Single(e => e.Name == "other.txt").ContainsLinks); // files never marked
        Assert.Null(_fs.List("source", "a/b/c").Entries.Single().ContainsLinks);
    }

    [Fact]
    public void Source_LinkedDirectoryItself_IsNotMarkedContaining()
    {
        Touch("d/f.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        _fs.CreateLink("d", "cat", "dl");
        var d = _fs.List("source", "").Entries.Single();
        Assert.Equal(1, d.LinkCount);
        Assert.Null(d.ContainsLinks);
    }

    [Fact]
    public void Library_DirectoryWithNestedSymlink_IsMarked_PlainDirIsNot()
    {
        Touch("f.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "top/mid/leaf"));
        Directory.CreateDirectory(Path.Combine(_lib, "empty"));
        _fs.CreateLink("f.txt", "top/mid/leaf", "l");

        var root = _fs.List("library", "").Entries;
        Assert.True(root.Single(e => e.Name == "top").ContainsLinks);
        Assert.Null(root.Single(e => e.Name == "empty").ContainsLinks);
        Assert.True(_fs.List("library", "top").Entries.Single().ContainsLinks);
        Assert.True(_fs.List("library", "top/mid").Entries.Single().ContainsLinks);
        var leaf = _fs.List("library", "top/mid/leaf").Entries.Single();
        Assert.True(leaf.IsSymlink);
        Assert.Null(leaf.ContainsLinks);
    }

    [Fact]
    public void Library_SymlinkedDirEntry_IsNeverMarked()
    {
        Touch("d/f.txt");
        _fs.CreateLink("d", "", "dl");
        Assert.Null(_fs.List("library", "").Entries.Single().ContainsLinks);
    }
}
