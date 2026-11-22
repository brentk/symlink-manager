using SymlinkManager.Models;
using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class FileSystemServiceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public FileSystemServiceTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(_lib);
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    private static int Status(Action a) => Assert.Throws<ServiceException>(a).Status;

    [Fact]
    public void List_SortsDirsFirstThenCaseInsensitive()
    {
        Directory.CreateDirectory(Path.Combine(_src, "zdir"));
        Directory.CreateDirectory(Path.Combine(_src, "Adir"));
        File.WriteAllText(Path.Combine(_src, "b.txt"), "x");
        File.WriteAllText(Path.Combine(_src, "A.txt"), "x");
        var r = _fs.List("source", "");
        Assert.Equal(["Adir", "zdir", "A.txt", "b.txt"], r.Entries.Select(e => e.Name));
        Assert.Null(r.Parent);
        Assert.Equal("source", r.Root);
    }

    [Fact]
    public void List_Subdir_HasParentAndPaths()
    {
        Directory.CreateDirectory(Path.Combine(_src, "a", "b"));
        File.WriteAllText(Path.Combine(_src, "a", "b", "f"), "x");
        var r = _fs.List("source", "/a/b/");
        Assert.Equal("a/b", r.Path);
        Assert.Equal("a", r.Parent);
        Assert.Equal("a/b/f", r.Entries.Single().Path);
        Assert.Equal("", _fs.List("source", "a").Parent);
    }

    [Fact]
    public void List_MissingDir_404() =>
        Assert.Equal(404, Status(() => _fs.List("library", "nope")));

    [Theory]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("a/../..")]
    [InlineData("a\\b")]
    public void Traversal_Rejected(string p) =>
        Assert.Equal(400, Status(() => _fs.List("source", p)));

    [Fact]
    public void SymlinkedDirEscape_Rejected()
    {
        var outside = Path.Combine(_tmp, "outside"); Directory.CreateDirectory(outside);
        File.CreateSymbolicLink(Path.Combine(_lib, "esc"), "../outside");
        Assert.Equal(400, Status(() => _fs.List("library", "esc")));
    }

    [Fact]
    public void List_ShowsSymlinkInfo()
    {
        File.WriteAllText(Path.Combine(_src, "f.txt"), "x");
        _fs.CreateLink("f.txt", "", "l");
        var e = _fs.List("library", "").Entries.Single();
        Assert.True(e.IsSymlink); Assert.False(e.IsDirectory);
        Assert.Equal(Path.Combine("..", "source", "f.txt"), e.LinkTarget);
    }

    [Fact]
    public void CreateLink_IsRelative_AndResolves()
    {
        Directory.CreateDirectory(Path.Combine(_src, "d"));
        File.WriteAllText(Path.Combine(_src, "d", "f.txt"), "hello");
        Directory.CreateDirectory(Path.Combine(_lib, "x", "y"));
        var e = _fs.CreateLink("d/f.txt", "x/y", "mine.txt");
        Assert.Equal("x/y/mine.txt", e.Path);
        var link = new FileInfo(Path.Combine(_lib, "x", "y", "mine.txt"));
        Assert.False(Path.IsPathRooted(link.LinkTarget!));
        Assert.Equal(Path.Combine("..", "..", "..", "source", "d", "f.txt"), link.LinkTarget);
        Assert.Equal("hello", File.ReadAllText(link.FullName));
    }

    [Fact]
    public void CreateLink_Directory()
    {
        Directory.CreateDirectory(Path.Combine(_src, "d"));
        var e = _fs.CreateLink("d", "", "dl");
        Assert.True(e.IsDirectory); Assert.True(e.IsSymlink);
    }

    [Fact]
    public void CreateLink_Collision_409()
    {
        File.WriteAllText(Path.Combine(_src, "f"), "x");
        File.WriteAllText(Path.Combine(_lib, "taken"), "y");
        Assert.Equal(409, Status(() => _fs.CreateLink("f", "", "taken")));
        _fs.CreateLink("f", "", "l");
        Assert.Equal(409, Status(() => _fs.CreateLink("f", "", "l")));
        Assert.Equal("y", File.ReadAllText(Path.Combine(_lib, "taken")));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("  ")] [InlineData("a/b")]
    [InlineData("..")] [InlineData("a..b")] [InlineData("a\\b")]
    public void CreateLink_InvalidName_400(string? name)
    {
        File.WriteAllText(Path.Combine(_src, "f"), "x");
        Assert.Equal(400, Status(() => _fs.CreateLink("f", "", name)));
    }

    [Fact]
    public void CreateLink_BadPaths_400()
    {
        File.WriteAllText(Path.Combine(_src, "f"), "x");
        Assert.Equal(400, Status(() => _fs.CreateLink("missing", "", "l")));
        Assert.Equal(400, Status(() => _fs.CreateLink("", "", "l")));
        Assert.Equal(400, Status(() => _fs.CreateLink("../x", "", "l")));
        Assert.Equal(400, Status(() => _fs.CreateLink("f", "../x", "l")));
        Assert.Equal(400, Status(() => _fs.CreateLink("f", "nodir", "l")));
    }

    [Fact]
    public void Replace_File_MovesTargetOverLink()
    {
        Directory.CreateDirectory(Path.Combine(_src, "d"));
        File.WriteAllText(Path.Combine(_src, "d", "f.txt"), "data");
        Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        _fs.CreateLink("d/f.txt", "cat", "renamed.txt");
        var e = _fs.Replace("cat/renamed.txt");
        Assert.False(e.IsSymlink);
        var p = Path.Combine(_lib, "cat", "renamed.txt");
        Assert.Null(new FileInfo(p).LinkTarget);
        Assert.Equal("data", File.ReadAllText(p));
        Assert.False(File.Exists(Path.Combine(_src, "d", "f.txt")));
    }

    [Fact]
    public void Replace_Directory()
    {
        Directory.CreateDirectory(Path.Combine(_src, "d"));
        File.WriteAllText(Path.Combine(_src, "d", "in.txt"), "z");
        _fs.CreateLink("d", "", "dd");
        var e = _fs.Replace("dd");
        Assert.True(e.IsDirectory); Assert.False(e.IsSymlink);
        Assert.True(File.Exists(Path.Combine(_lib, "dd", "in.txt")));
        Assert.False(Directory.Exists(Path.Combine(_src, "d")));
    }

    [Fact]
    public void Replace_Errors()
    {
        File.WriteAllText(Path.Combine(_lib, "regular"), "x");
        Assert.Equal(400, Status(() => _fs.Replace("regular")));
        Assert.Equal(400, Status(() => _fs.Replace("")));
        Assert.Equal(400, Status(() => _fs.Replace("../x")));

        // broken link (target missing)
        File.WriteAllText(Path.Combine(_src, "f"), "x");
        _fs.CreateLink("f", "", "l");
        File.Delete(Path.Combine(_src, "f"));
        Assert.Equal(400, Status(() => _fs.Replace("l")));

        // target outside source
        File.WriteAllText(Path.Combine(_tmp, "other"), "x");
        File.CreateSymbolicLink(Path.Combine(_lib, "out"), "../other");
        Assert.Equal(400, Status(() => _fs.Replace("out")));
        Assert.True(File.Exists(Path.Combine(_tmp, "other")));
    }
}
