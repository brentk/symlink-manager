using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class CreateFolderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm8-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public CreateFolderTests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(Path.Combine(_lib, "cat"));
        File.WriteAllText(Path.Combine(_src, "f.txt"), "x");
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    [Fact]
    public void CreatesFolder_AtRootAndNested_AndItAppearsInListing()
    {
        var a = _fs.CreateFolder("", "TV");
        Assert.True(a.IsDirectory); Assert.False(a.IsSymlink); Assert.Equal("TV", a.Path);
        var b = _fs.CreateFolder("cat", "sub");
        Assert.Equal("cat/sub", b.Path);
        Assert.True(Directory.Exists(Path.Combine(_lib, "cat", "sub")));
        Assert.Contains(_fs.List("library", "").Entries, e => e.Name == "TV" && e.IsDirectory);
        Assert.Contains(_fs.List("library", "cat").Entries, e => e.Name == "sub");
    }

    [Theory]
    [InlineData("")] [InlineData("  ")] [InlineData("a/b")] [InlineData("..")]
    [InlineData(".")] [InlineData("a\\b")] [InlineData("x..y")]
    public void RejectsInvalidNames(string name) =>
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.CreateFolder("", name)).Status);

    [Fact]
    public void ExistingFolderFileOrLink_Is409_AndNothingOverwritten()
    {
        File.WriteAllText(Path.Combine(_lib, "afile"), "keep");
        _fs.CreateLink("f.txt", "cat", "alink");
        Assert.Equal(409, Assert.Throws<ServiceException>(() => _fs.CreateFolder("", "cat")).Status);
        Assert.Equal(409, Assert.Throws<ServiceException>(() => _fs.CreateFolder("", "afile")).Status);
        Assert.Equal(409, Assert.Throws<ServiceException>(() => _fs.CreateFolder("cat", "alink")).Status);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_lib, "afile")));
    }

    [Fact]
    public void MissingParent_TraversalAndSymlinkedDirParent_Are400()
    {
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.CreateFolder("nope", "x")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.CreateFolder("../outside", "x")).Status);
        _fs.CreateLink("f.txt", "", "l"); // a file link isn't a directory either
        Assert.Equal(400, Assert.Throws<ServiceException>(() => _fs.CreateFolder("l", "x")).Status);
    }

    [Fact]
    public void NestedSource_CannotCreateInsideItOrShadowIt()
    {
        var data = Path.Combine(_tmp, "data");
        var proc = Path.Combine(data, "processing");
        Directory.CreateDirectory(proc);
        var fs = new FileSystemService(proc, data);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => fs.CreateFolder("processing", "x")).Status);
        Assert.Equal(409, Assert.Throws<ServiceException>(() => fs.CreateFolder("", "processing")).Status);
        Assert.Equal("type_a", fs.CreateFolder("", "type_a").Name);
    }
}
