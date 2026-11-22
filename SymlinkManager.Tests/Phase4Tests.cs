using SymlinkManager.Models;
using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class Phase4Tests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm4-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib, _outside;
    private readonly FileSystemService _fs;

    public Phase4Tests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library"); _outside = Path.Combine(_tmp, "outside");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(_lib); Directory.CreateDirectory(_outside);
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    private static int Status(Action a) => Assert.Throws<ServiceException>(a).Status;

    [Theory]
    [InlineData("a/b")] [InlineData("a\\b")] [InlineData("..")] [InlineData(".")] [InlineData("")]
    [InlineData("   ")] [InlineData("a\0b")] [InlineData(null)] [InlineData("x/../y")]
    public void CreateLink_BadNames_400(string? name)
    {
        File.WriteAllText(Path.Combine(_src, "f"), "x");
        Assert.Equal(400, Status(() => _fs.CreateLink("f", "", name)));
        Assert.Empty(Directory.GetFileSystemEntries(_lib));
    }

    [Fact]
    public void CreateLink_ThroughEscapingSourceSymlink_400()
    {
        File.WriteAllText(Path.Combine(_outside, "secret"), "x");
        Directory.CreateSymbolicLink(Path.Combine(_src, "esc"), "../outside");
        Assert.Equal(400, Status(() => _fs.CreateLink("esc/secret", "", "s")));
    }

    [Fact]
    public void Replace_TargetViaEscapingSymlinkDir_DoesNotMoveOutsideFile()
    {
        var secret = Path.Combine(_outside, "secret");
        File.WriteAllText(secret, "x");
        Directory.CreateSymbolicLink(Path.Combine(_src, "esc"), "../outside");
        File.CreateSymbolicLink(Path.Combine(_lib, "evil"), "../source/esc/secret");
        Assert.Equal(400, Status(() => _fs.Replace("evil")));
        Assert.True(File.Exists(secret));
        Assert.NotNull(new FileInfo(Path.Combine(_lib, "evil")).LinkTarget);
    }

    [Fact]
    public void Replace_LinkWithOutsideTarget_400()
    {
        File.WriteAllText(Path.Combine(_outside, "o"), "x");
        File.CreateSymbolicLink(Path.Combine(_lib, "o"), "../outside/o");
        Assert.Equal(400, Status(() => _fs.Replace("o")));
        Assert.True(File.Exists(Path.Combine(_outside, "o")));
    }

    [Fact]
    public void Replace_RegularFile_400_AndNotDeleted()
    {
        File.WriteAllText(Path.Combine(_lib, "real"), "keep");
        Assert.Equal(400, Status(() => _fs.Replace("real")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_lib, "real")));
    }
}
