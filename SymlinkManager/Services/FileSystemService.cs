using SymlinkManager.Models;

namespace SymlinkManager.Services;

public class FileSystemService
{
    public PathResolver Source { get; }
    public PathResolver Library { get; }

    public FileSystemService(string sourceDir, string libraryDir)
    {
        Source = new PathResolver(sourceDir);
        Library = new PathResolver(libraryDir);
        // When the source directory lives inside the library directory, the source folder is
        // excluded from the library view and from the link scan (it is the pool of files being
        // processed, not part of the categorised library).
        if (Source.RootPath != Library.RootPath && Library.IsLexicallyInside(Source.RootPath))
            _excluded = Library.ToVirtual(Source.RootPath);
    }

    private readonly string? _excluded; // library-virtual path of the source dir, if nested

    private bool IsExcluded(string libVirtual) =>
        _excluded != null && (libVirtual == _excluded ||
            libVirtual.StartsWith(_excluded + "/", StringComparison.Ordinal));

    public ConfigResult GetConfig() =>
        new(Path.GetFileName(Source.RootPath), Path.GetFileName(Library.RootPath));

    public ListResult List(string rootName, string? path)
    {
        var resolver = rootName == "source" ? Source : Library;
        var vpath = PathResolver.Normalize(path);
        if (rootName != "source" && IsExcluded(vpath)) throw new ServiceException(404, "Directory not found.");
        var real = resolver.Resolve(vpath);
        if (!Directory.Exists(real)) throw new ServiceException(404, "Directory not found.");

        Dictionary<string, int>? counts = null;
        // Directories with a link somewhere beneath them (source: a link targets something inside;
        // library: a symlink lives inside). Derived from the single library scan.
        HashSet<string> containing = new();
        var infos = new DirectoryInfo(real).EnumerateFileSystemInfos().ToList();
        if (rootName == "source")
        {
            counts = new();
            foreach (var l in ScanLibrary())
            {
                if (l.SourceVirtual == null) continue;
                counts[l.SourceVirtual] = counts.GetValueOrDefault(l.SourceVirtual) + 1;
                AddAncestors(containing, l.SourceVirtual);
            }
        }
        else if (infos.Any(i => i is DirectoryInfo && i.LinkTarget == null))
        {
            foreach (var l in ScanLibrary()) AddAncestors(containing, l.LibraryPath);
        }

        var entries = new List<Entry>();
        foreach (var info in infos)
        {
            var isLink = info.LinkTarget != null;
            bool isDir = isLink ? Directory.Exists(info.FullName) : info is DirectoryInfo;
            var epath = vpath == "" ? info.Name : vpath + "/" + info.Name;
            if (rootName != "source" && epath == _excluded) continue; // hide the nested source dir
            var entry = new Entry(info.Name, epath, isDir, isLink, info.LinkTarget);
            if (counts != null) entry = entry with { LinkCount = counts.GetValueOrDefault(epath) };
            else if (isLink) entry = entry with { Target = TargetFor(info.FullName, info.LinkTarget!) };
            if (!isLink && isDir && containing.Contains(epath)) entry = entry with { ContainsLinks = true };
            entries.Add(entry);
        }
        entries.Sort((a, b) => a.IsDirectory != b.IsDirectory
            ? (a.IsDirectory ? -1 : 1)
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var c and not 0 ? c
            : string.CompareOrdinal(a.Name, b.Name));

        string? parent = null;
        if (vpath != "")
        {
            var i = vpath.LastIndexOf('/');
            parent = i < 0 ? "" : vpath[..i];
        }
        return new ListResult(rootName, vpath, parent, entries);
    }

    /// <summary>Adds every strict ancestor directory of a virtual path ("a/b/c" -> "a", "a/b").</summary>
    private static void AddAncestors(HashSet<string> set, string vpath)
    {
        for (var i = vpath.LastIndexOf('/'); i > 0; i = vpath.LastIndexOf('/', i - 1))
            set.Add(vpath[..i]);
    }

    private record LinkRec(string FullPath, string LibraryPath, string LibraryParent, string Name, string? SourceFull, string? SourceVirtual);

    private string? ResolveInSource(string linkFullPath, string linkTarget)
    {
        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(linkFullPath)!, linkTarget));
        full = Path.TrimEndingDirectorySeparator(full);
        return Source.IsLexicallyInside(full) ? full : null;
    }

    private TargetInfo? TargetFor(string linkFullPath, string linkTarget)
    {
        var full = ResolveInSource(linkFullPath, linkTarget);
        if (full == null) return null;
        var v = Source.ToVirtual(full);
        bool isDir = Directory.Exists(full);
        bool exists = isDir || File.Exists(full);
        string? parent = null;
        if (v != "") { var i = v.LastIndexOf('/'); parent = i < 0 ? "" : v[..i]; }
        return new TargetInfo(v, exists, isDir, parent);
    }

    /// <summary>Recursively list all symlinks in the library without following symlinked dirs.</summary>
    private List<LinkRec> ScanLibrary()
    {
        var result = new List<LinkRec>();
        void Walk(string dir, string vdir)
        {
            List<FileSystemInfo> items;
            try { items = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var info in items)
            {
                var vpath = vdir == "" ? info.Name : vdir + "/" + info.Name;
                if (vpath == _excluded) continue; // don't scan the nested source dir
                if (info.LinkTarget != null)
                {
                    var full = ResolveInSource(info.FullName, info.LinkTarget);
                    result.Add(new LinkRec(info.FullName, vpath, vdir, info.Name, full, full == null ? null : Source.ToVirtual(full)));
                }
                else if (info is DirectoryInfo) Walk(info.FullName, vpath);
            }
        }
        Walk(Library.RootPath, "");
        return result;
    }

    public List<LinkPair> GetLinks(string? sourcePath, string? libraryPath)
    {
        var srcV = PathResolver.Normalize(sourcePath);
        var libV = PathResolver.Normalize(libraryPath);
        Source.Resolve(srcV);
        if (IsExcluded(libV)) throw new ServiceException(404, "Directory not found.");
        var libReal = Library.Resolve(libV);
        if (!Directory.Exists(libReal)) throw new ServiceException(404, "Directory not found.");
        var result = new List<LinkPair>();
        foreach (var info in new DirectoryInfo(libReal).EnumerateFileSystemInfos())
        {
            if (info.LinkTarget == null) continue;
            var t = TargetFor(info.FullName, info.LinkTarget);
            if (t == null || t.Path == "" || t.ParentPath != srcV) continue;
            result.Add(new LinkPair(libV == "" ? info.Name : libV + "/" + info.Name, t.Path));
        }
        return result;
    }

    public List<SourceLink> GetSourceLinks(string? path)
    {
        var v = PathResolver.Normalize(path);
        Source.Resolve(v, allowFinalSymlink: true);
        return ScanLibrary().Where(l => l.SourceVirtual == v)
            .OrderBy(l => l.LibraryPath, StringComparer.OrdinalIgnoreCase)
            .Select(l => new SourceLink(l.LibraryPath, l.LibraryParent, l.Name)).ToList();
    }

    public static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\') ||
            name.Contains('\0') || name == "." || name == ".." || name.Contains(".."))
            throw new ServiceException(400, "Invalid link name.");
    }

    public Entry CreateLink(string? sourcePath, string? libraryDir, string? name)
    {
        ValidateName(name);
        var srcVirtual = PathResolver.Normalize(sourcePath);
        if (srcVirtual == "") throw new ServiceException(400, "Cannot link the source root.");
        var src = Source.Resolve(srcVirtual, allowFinalSymlink: true);
        if (!File.Exists(src) && !Directory.Exists(src) && new FileInfo(src).LinkTarget == null)
            throw new ServiceException(400, "Source path not found.");

        var libVirtual = PathResolver.Normalize(libraryDir);
        if (IsExcluded(libVirtual)) throw new ServiceException(400, "Library directory not found.");
        var libReal = Library.Resolve(libVirtual);
        if (!Directory.Exists(libReal)) throw new ServiceException(400, "Library directory not found.");

        var linkPath = Path.Combine(libReal, name!);
        if (File.Exists(linkPath) || Directory.Exists(linkPath) || new FileInfo(linkPath).LinkTarget != null)
            throw new ServiceException(409, "An entry with that name already exists.");

        var relative = Path.GetRelativePath(libReal, src);
        try { File.CreateSymbolicLink(linkPath, relative); }
        catch (IOException e) { throw new ServiceException(409, e.Message); }

        var isDir = Directory.Exists(linkPath);
        return new Entry(name!, libVirtual == "" ? name! : libVirtual + "/" + name, isDir, true, relative);
    }

    public Entry Replace(string? libraryPath)
    {
        var libVirtual = PathResolver.Normalize(libraryPath);
        if (libVirtual == "" || IsExcluded(libVirtual)) throw new ServiceException(400, "Not a symlink.");
        var linkPath = Library.Resolve(libVirtual, allowFinalSymlink: true);
        var linkInfo = new FileInfo(linkPath);
        if (linkInfo.LinkTarget == null) throw new ServiceException(400, "Not a symlink.");

        var linkDir = Path.GetDirectoryName(linkPath)!;
        var target = Path.GetFullPath(Path.Combine(linkDir, linkInfo.LinkTarget));
        if (target == Source.RootPath || !Source.IsLexicallyInside(target))
            throw new ServiceException(400, "Link target is outside the source directory.");
        // Target must not be reached through a symlinked directory that escapes the source root.
        Source.Resolve(Source.ToVirtual(target), allowFinalSymlink: true);
        bool targetIsDir = Directory.Exists(target);
        if (!targetIsDir && !File.Exists(target))
            throw new ServiceException(400, "Link target does not exist.");
        if (new FileInfo(target).LinkTarget != null)
            throw new ServiceException(400, "Link target is itself a symlink.");

        var saved = linkInfo.LinkTarget;
        var others = ScanLibrary().Where(l => l.SourceFull != null && l.FullPath != linkPath &&
            (l.SourceFull == target || l.SourceFull.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.Ordinal))).ToList();
        try
        {
            File.Delete(linkPath); // removes the link only
            if (targetIsDir) Directory.Move(target, linkPath);
            else File.Move(target, linkPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(linkPath) && !Directory.Exists(linkPath))
                File.CreateSymbolicLink(linkPath, saved);
            throw new ServiceException(409, "Could not move target: " + e.Message);
        }
        foreach (var l in others)
        {
            var newTarget = linkPath + l.SourceFull![target.Length..];
            var rel = Path.GetRelativePath(Path.GetDirectoryName(l.FullPath)!, newTarget);
            File.Delete(l.FullPath);
            File.CreateSymbolicLink(l.FullPath, rel);
        }
        return new Entry(Path.GetFileName(linkPath), libVirtual, targetIsDir, false, null);
    }
}
