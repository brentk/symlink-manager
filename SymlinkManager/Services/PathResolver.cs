using SymlinkManager.Models;

namespace SymlinkManager.Services;

/// <summary>Maps virtual paths (relative to a root, '/' separated) to real paths, rejecting escapes.</summary>
public class PathResolver
{
    public string RootPath { get; }
    private readonly string _realRoot;

    public PathResolver(string root)
    {
        RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _realRoot = RealPath(RootPath);
    }

    public static string[] Segments(string? virtualPath)
    {
        if (string.IsNullOrEmpty(virtualPath)) return [];
        if (virtualPath.Contains('\0') || virtualPath.Contains('\\'))
            throw new ServiceException(400, "Invalid path.");
        var segs = virtualPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var s in segs)
            if (s == ".." || s == ".") throw new ServiceException(400, "Invalid path.");
        return segs;
    }

    public static string Normalize(string? virtualPath) => string.Join('/', Segments(virtualPath));

    /// <summary>
    /// Resolve a virtual path. Intermediate symlinked directories (and the last one unless
    /// allowFinalSymlink) must resolve inside the root.
    /// </summary>
    public string Resolve(string? virtualPath, bool allowFinalSymlink = false)
    {
        var segs = Segments(virtualPath);
        var current = RootPath;
        for (int i = 0; i < segs.Length; i++)
        {
            current = Path.Combine(current, segs[i]);
            bool last = i == segs.Length - 1;
            if (last && allowFinalSymlink) break;
            var info = new FileInfo(current);
            if (info.LinkTarget != null && !IsInside(RealPath(current)))
                throw new ServiceException(400, "Path escapes root.");
        }
        return current;
    }

    public bool IsInside(string realPath) =>
        realPath == _realRoot || realPath.StartsWith(_realRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>True if an absolute (normalized, non-resolved) path lies lexically inside the root.</summary>
    public bool IsLexicallyInside(string fullPath)
    {
        fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        return fullPath == RootPath || fullPath.StartsWith(RootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>Virtual path for a real path inside the root (lexical).</summary>
    public string ToVirtual(string fullPath)
    {
        var rel = Path.GetRelativePath(RootPath, Path.GetFullPath(fullPath));
        return rel == "." ? "" : rel.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string RealPath(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            var t = info.ResolveLinkTarget(true);
            return Path.TrimEndingDirectorySeparator(t?.FullName ?? Path.GetFullPath(path));
        }
        catch (IOException) { return Path.GetFullPath(path); }
    }
}
