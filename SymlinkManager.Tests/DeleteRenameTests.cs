using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class DeleteRenameTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm9-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public DeleteRenameTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(Path.Combine(_lib, "cat", "inner"));
        File.WriteAllText(Path.Combine(_src, "f.txt"), "x");
        File.WriteAllText(Path.Combine(_lib, "plain.txt"), "p");
        File.CreateSymbolicLink(Path.Combine(_lib, "cat", "inner", "l"), "../../../source/f.txt");
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    [Fact]
    public void DeleteLink_RemovesLinkOnly()
    {
        _fs.Delete("cat/inner/l");
        Assert.False(new FileInfo(Path.Combine(_lib, "cat", "inner", "l")).Exists);
        Assert.True(File.Exists(Path.Combine(_src, "f.txt")));
    }

    [Fact]
    public void DeleteFileAndDirectory_Work_AndRootIsRefused()
    {
        _fs.Delete("plain.txt");
        _fs.Delete("cat");
        Assert.False(Directory.Exists(Path.Combine(_lib, "cat")));
        Assert.True(File.Exists(Path.Combine(_src, "f.txt")));
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.Delete("")).Status);
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.Delete("nope")).Status);
    }

    [Fact]
    public void RenameLink_KeepsTargetAndUpdatesScan()
    {
        var e = _fs.Rename("cat/inner/l", "renamed");
        Assert.True(e.IsSymlink); Assert.Equal("cat/inner/renamed", e.Path);
        Assert.Equal("cat/inner/renamed", Assert.Single(_fs.GetSourceLinks("f.txt")).LibraryPath);
        Assert.Equal("x", File.ReadAllText(Path.Combine(_lib, "cat", "inner", "renamed")));
    }

    [Fact]
    public void RenameDirectory_MovesLinksInside_AndRejectsBadOrExistingNames()
    {
        _fs.Rename("cat", "cat2");
        Assert.Equal("cat2/inner/l", Assert.Single(_fs.GetSourceLinks("f.txt")).LibraryPath);
        Assert.Equal(409, Assert.Throws<ServiceException>(() => _fs.Rename("cat2", "plain.txt")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.Rename("cat2", "a/b")).Status);
    }

    [Fact]
    public void NestedSource_CannotBeDeletedRenamedOrItsAncestorDeleted()
    {
        var root = Path.Combine(_tmp, "nest"); var proc = Path.Combine(root, "group", "processing");
        Directory.CreateDirectory(proc);
        var fs = new FileSystemService(proc, root);
        Assert.Equal(404, Assert.Throws<ServiceException>(() => fs.Delete("group/processing")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => fs.Delete("group")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => fs.Rename("group", "g2")).Status);
    }
}
