using SymlinkManager.Models;
using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class PathResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "slm-pr-" + Guid.NewGuid().ToString("N"));
    public PathResolverTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("/")]
    public void RootVariants_ResolveToRoot(string? p) =>
        Assert.Equal(_root, new PathResolver(_root).Resolve(p));

    [Fact]
    public void Resolves_Nested() =>
        Assert.Equal(Path.Combine(_root, "a", "b"), new PathResolver(_root).Resolve("/a//b/"));

    [Theory]
    [InlineData("..")] [InlineData("a/../b")] [InlineData("./a")] [InlineData("a\\b")] [InlineData("a\0b")]
    public void Rejects(string p) =>
        Assert.Equal(400, Assert.Throws<ServiceException>(() => new PathResolver(_root).Resolve(p)).Status);

    [Fact]
    public void ToVirtual_RoundTrips()
    {
        var r = new PathResolver(_root);
        Assert.Equal("a/b", r.ToVirtual(r.Resolve("a/b")));
        Assert.Equal("", r.ToVirtual(_root));
    }

    [Fact]
    public void IsLexicallyInside_RejectsSiblingPrefix()
    {
        var r = new PathResolver(_root);
        Assert.True(r.IsLexicallyInside(Path.Combine(_root, "x")));
        Assert.False(r.IsLexicallyInside(_root + "2/x"));
    }
}
