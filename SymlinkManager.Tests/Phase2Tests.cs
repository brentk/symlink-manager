using SymlinkManager.Models;
using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class Phase2Tests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "slm2-" + Guid.NewGuid().ToString("N"));
    private readonly string _src, _lib;
    private readonly FileSystemService _fs;

    public Phase2Tests()
    {
        _src = Path.Combine(_tmp, "source"); _lib = Path.Combine(_tmp, "library");
        Directory.CreateDirectory(_src); Directory.CreateDirectory(_lib);
        _fs = new FileSystemService(_src, _lib);
    }
    public void Dispose() => Directory.Delete(_tmp, true);

    private void Touch(string rel) { var p = Path.Combine(_src, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }
    private string Target(string libRel) => new FileInfo(Path.Combine(_lib, libRel)).LinkTarget!;
    private string Resolved(string libRel) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.Combine(_lib, libRel))!, Target(libRel)));

    [Fact]
    public void LinkCount_MultipleLinksIncludingNested()
    {
        Touch("d/f.txt"); Touch("other.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "sub/deep"));
        _fs.CreateLink("d/f.txt", "", "a");
        _fs.CreateLink("d/f.txt", "sub", "b");
        _fs.CreateLink("d/f.txt", "sub/deep", "c");
        var root = _fs.List("source", "").Entries;
        Assert.Equal(0, root.Single(e => e.Name == "other.txt").LinkCount);
        Assert.Equal(0, root.Single(e => e.Name == "d").LinkCount);
        Assert.Equal(3, _fs.List("source", "d").Entries.Single().LinkCount);
    }

    [Fact]
    public void LinkCount_DoesNotFollowSymlinkedLibraryDirs()
    {
        Touch("f.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "real"));
        _fs.CreateLink("f.txt", "real", "l");
        Directory.CreateSymbolicLink(Path.Combine(_lib, "loop"), ".");
        Assert.Equal(1, _fs.List("source", "").Entries.Single().LinkCount);
    }

    [Fact]
    public void Target_ExistingBrokenAndOutside()
    {
        Touch("d/f.txt"); Touch("top.txt");
        _fs.CreateLink("d/f.txt", "", "ok");
        _fs.CreateLink("d", "", "dirlink");
        File.CreateSymbolicLink(Path.Combine(_lib, "broken"), "../source/d/gone.txt");
        File.CreateSymbolicLink(Path.Combine(_lib, "outside"), "../../etc/passwd");
        File.CreateSymbolicLink(Path.Combine(_lib, "tophop"), "../source/top.txt");
        var e = _fs.List("library", "").Entries.ToDictionary(x => x.Name);
        Assert.Equal(new TargetInfo("d/f.txt", true, false, "d"), e["ok"].Target);
        Assert.Equal(new TargetInfo("d", true, true, ""), e["dirlink"].Target);
        Assert.Equal(new TargetInfo("d/gone.txt", false, false, "d"), e["broken"].Target);
        Assert.Null(e["outside"].Target);
        Assert.Equal("", e["tophop"].Target!.ParentPath);
    }

    [Fact]
    public void Links_FiltersByDirs()
    {
        Touch("d/f.txt"); Touch("d/g.txt"); Touch("d/sub/h.txt"); Touch("z.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "L"));
        _fs.CreateLink("d/f.txt", "L", "f");
        _fs.CreateLink("d/g.txt", "L", "g2");
        _fs.CreateLink("d/sub/h.txt", "L", "h");
        _fs.CreateLink("z.txt", "L", "z");
        _fs.CreateLink("d/f.txt", "", "rootlink");
        var r = _fs.GetLinks("d", "L");
        Assert.Equal(["L/f=d/f.txt", "L/g2=d/g.txt"], r.Select(x => x.LibraryPath + "=" + x.SourcePath).OrderBy(x => x));
        Assert.Equal(["z.txt"], _fs.GetLinks("", "L").Select(x => x.SourcePath));
        Assert.Equal(404, Assert.Throws<ServiceException>(() => _fs.GetLinks("d", "missing")).Status);
    }

    [Fact]
    public void SourceLinks_ListsAllIncludingMultiple()
    {
        Touch("f.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "a/b"));
        _fs.CreateLink("f.txt", "", "one");
        _fs.CreateLink("f.txt", "a/b", "two");
        var r = _fs.GetSourceLinks("f.txt");
        Assert.Equal(2, r.Count);
        Assert.Contains(new SourceLink("a/b/two", "a/b", "two"), r);
        Assert.Contains(new SourceLink("one", "", "one"), r);
        Assert.Empty(_fs.GetSourceLinks("nothing"));
    }

    [Fact]
    public void Replace_File_RepointsOtherLinks()
    {
        Touch("d/f.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "x/y"));
        _fs.CreateLink("d/f.txt", "", "main");
        _fs.CreateLink("d/f.txt", "x/y", "other");
        _fs.CreateLink("d/f.txt", "x", "third");
        _fs.Replace("main");
        Assert.True(File.Exists(Path.Combine(_lib, "main")));
        Assert.Null(new FileInfo(Path.Combine(_lib, "main")).LinkTarget);
        Assert.Equal(Path.Combine(_lib, "main"), Resolved("x/y/other"));
        Assert.Equal("../../main", Target("x/y/other"));
        Assert.Equal("../main", Target("x/third"));
        Assert.Equal("x", File.ReadAllText(Path.Combine(_lib, "x/y/other")));
    }

    [Fact]
    public void Replace_Directory_RepointsLinksToDirAndChildren()
    {
        Touch("d/sub/f.txt"); Touch("keep.txt");
        Directory.CreateDirectory(Path.Combine(_lib, "x"));
        _fs.CreateLink("d", "", "main");
        _fs.CreateLink("d", "x", "dirlink");
        _fs.CreateLink("d/sub/f.txt", "x", "childlink");
        _fs.CreateLink("keep.txt", "x", "keeplink");
        _fs.Replace("main");
        Assert.Equal("../main", Target("x/dirlink"));
        Assert.Equal("../main/sub/f.txt", Target("x/childlink"));
        Assert.Equal("../../source/keep.txt", Target("x/keeplink"));
        Assert.Equal("x", File.ReadAllText(Path.Combine(_lib, "x/childlink")));
        Assert.False(Directory.Exists(Path.Combine(_src, "d")));
    }
}
