using SymlinkManager.Models;

namespace SymlinkManager.Services;

public class FileSystemService
{
    public PathResolver Source { get; }
    public PathResolver Library { get; }

    // Scan cache. The library-wide scan is slow on big/slow disks, so with a TTL > 0 results are
    // cached: always served from the cache once it exists, and refreshed in the background once
    // older than the TTL. TTL zero (the default) disables caching: every call scans synchronously.
    private readonly TimeSpan _cacheTtl;
    private readonly object _cacheLock = new();
    private List<LinkRec>? _cache;
    private DateTime _cacheTime;
    private Task<List<LinkRec>>? _inflight;
    private int _gen; // bumped by mutations so an in-flight scan that predates them is discarded

    public FileSystemService(string sourceDir, string libraryDir, TimeSpan? scanCacheTtl = null)
    {
        _cacheTtl = scanCacheTtl ?? TimeSpan.Zero;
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

    /// <summary>Usage of the filesystem holding the library directory (same numbers as <c>df</c>).</summary>
    public DiskResult GetDisk()
    {
        try
        {
            var d = new DriveInfo(Library.RootPath);
            return new DiskResult(d.TotalSize - d.TotalFreeSpace, d.TotalSize, d.AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        { throw new ServiceException(503, "Disk usage is unavailable."); }
    }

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

    /// <summary>Starts a background scan so the first request doesn't pay for it (no-op without a cache).</summary>
    public void WarmUp()
    {
        if (_cacheTtl <= TimeSpan.Zero) return;
        lock (_cacheLock) StartRefreshLocked();
    }

    /// <summary>Library link scan, via the cache when enabled. fresh=true waits for a new scan.</summary>
    private List<LinkRec> ScanLibrary(bool fresh = false)
    {
        if (_cacheTtl <= TimeSpan.Zero) return ScanLibraryUncached();
        Task<List<LinkRec>> task;
        lock (_cacheLock)
        {
            if (!fresh && _cache != null)
            {
                if (DateTime.UtcNow - _cacheTime >= _cacheTtl) StartRefreshLocked(); // stale: refresh behind the scenes
                return _cache;
            }
            task = StartRefreshLocked();
        }
        return task.GetAwaiter().GetResult();
    }

    // Must be called with _cacheLock held. Single-flight: concurrent callers share one scan.
    private Task<List<LinkRec>> StartRefreshLocked()
    {
        if (_inflight != null) return _inflight;
        var gen = _gen;
        var t = Task.Run(() =>
        {
            var result = ScanLibraryUncached();
            lock (_cacheLock)
            {
                if (gen == _gen) { _cache = result; _cacheTime = DateTime.UtcNow; }
            }
            return result;
        });
        _inflight = t;
        t.ContinueWith(_ => { lock (_cacheLock) { if (_inflight == t) _inflight = null; } },
            TaskScheduler.Default);
        return t;
    }

    /// <summary>Applies a change to the cached scan (copy-on-write) so the UI sees it immediately.</summary>
    private void CacheMutate(Func<List<LinkRec>, List<LinkRec>> change, bool expire)
    {
        if (_cacheTtl <= TimeSpan.Zero) return;
        lock (_cacheLock)
        {
            _gen++; // any scan already running predates this change: don't let it overwrite the cache
            if (_cache == null) return;
            _cache = change(_cache);
            if (expire) _cacheTime = DateTime.MinValue; // next request triggers a background rescan
        }
    }

    /// <summary>Recursively list all symlinks in the library without following symlinked dirs.</summary>
    private List<LinkRec> ScanLibraryUncached()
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

    /// <summary>
    /// Indirect connections between the two displayed folders, for faint connector lines: pairs of
    /// (library row, source row) where a link exists but the row is not the link / its target itself.
    /// A source row is the displayed item, or the displayed folder that contains a linked item; a
    /// library row is the displayed link, or the displayed folder that contains one. Pairs where
    /// both rows are the link and its target are the solid lines from <see cref="GetLinks"/>.
    /// </summary>
    public List<LinkPair> GetRelatedLinks(string? sourcePath, string? libraryPath)
    {
        var srcV = PathResolver.Normalize(sourcePath);
        var libV = PathResolver.Normalize(libraryPath);
        Source.Resolve(srcV);
        if (IsExcluded(libV)) throw new ServiceException(404, "Directory not found.");
        if (!Directory.Exists(Library.Resolve(libV))) throw new ServiceException(404, "Directory not found.");

        // The displayed row (direct child of the folder) at or above a path, or null if it's elsewhere.
        static string? RowOf(string folder, string path)
        {
            var prefix = folder == "" ? "" : folder + "/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.Length == prefix.Length) return null;
            var slash = path.IndexOf('/', prefix.Length);
            return slash < 0 ? path : path[..slash];
        }

        var seen = new HashSet<(string, string)>();
        var result = new List<LinkPair>();
        foreach (var l in ScanLibrary())
        {
            if (l.SourceVirtual == null) continue;
            var srow = RowOf(srcV, l.SourceVirtual);
            var lrow = RowOf(libV, l.LibraryPath);
            if (srow == null || lrow == null) continue;
            if (srow == l.SourceVirtual && lrow == l.LibraryPath) continue; // direct: drawn as a solid line
            if (seen.Add((srow, lrow))) result.Add(new LinkPair(lrow, srow));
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

    public Entry CreateFolder(string? libraryDir, string? name)
    {
        ValidateName(name);
        var libVirtual = PathResolver.Normalize(libraryDir);
        if (IsExcluded(libVirtual)) throw new ServiceException(400, "Library directory not found.");
        var libReal = Library.Resolve(libVirtual);
        if (!Directory.Exists(libReal) || new DirectoryInfo(libReal).LinkTarget != null)
            throw new ServiceException(400, "Library directory not found.");

        var path = Path.Combine(libReal, name!);
        if (File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget != null)
            throw new ServiceException(409, "An entry with that name already exists.");
        try { Directory.CreateDirectory(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ServiceException(409, "Could not create folder: " + e.Message); }
        return new Entry(name!, libVirtual == "" ? name! : libVirtual + "/" + name, true, false, null);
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
        var libPath = libVirtual == "" ? name! : libVirtual + "/" + name;
        var srcFull = ResolveInSource(linkPath, relative);
        var rec = new LinkRec(linkPath, libPath, libVirtual, name!, srcFull, srcFull == null ? null : Source.ToVirtual(srcFull));
        CacheMutate(c => new List<LinkRec>(c) { rec }, expire: false);
        return new Entry(name!, libPath, isDir, true, relative);
    }

    // Resolves a library entry for delete/rename: not the root, not the hidden nested source dir.
    private string ResolveLibraryEntry(string libVirtual)
    {
        if (libVirtual == "") throw new ServiceException(400, "Cannot modify the library root.");
        if (IsExcluded(libVirtual)) throw new ServiceException(404, "Entry not found.");
        var real = Library.Resolve(libVirtual, allowFinalSymlink: true);
        var info = new FileInfo(real);
        if (info.LinkTarget == null && !File.Exists(real) && !Directory.Exists(real))
            throw new ServiceException(404, "Entry not found.");
        return real;
    }

    // True if the (library-virtual) directory is, or sits above, the nested source directory.
    private bool ContainsSource(string libVirtual) =>
        _excluded != null && (_excluded == libVirtual || _excluded.StartsWith(libVirtual + "/", StringComparison.Ordinal));

    /// <summary>Deletes a library file, symlink (the link only, never its target) or directory (recursively).</summary>
    public void Delete(string? libraryPath)
    {
        var v = PathResolver.Normalize(libraryPath);
        var real = ResolveLibraryEntry(v);
        if (ContainsSource(v)) throw new ServiceException(400, "That folder contains the source directory.");
        try
        {
            if (new FileInfo(real).LinkTarget != null) File.Delete(real);
            else if (Directory.Exists(real)) Directory.Delete(real, recursive: true);
            else File.Delete(real);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ServiceException(409, "Could not delete: " + e.Message); }
        CacheMutate(c => c.Where(r => r.LibraryPath != v && !r.LibraryPath.StartsWith(v + "/", StringComparison.Ordinal)).ToList(),
            expire: true);
    }

    /// <summary>Renames a library file, symlink or directory within its current folder.</summary>
    public Entry Rename(string? libraryPath, string? newName)
    {
        ValidateName(newName);
        var v = PathResolver.Normalize(libraryPath);
        var real = ResolveLibraryEntry(v);
        if (ContainsSource(v)) throw new ServiceException(400, "That folder contains the source directory.");
        var info = new FileInfo(real);
        var isLink = info.LinkTarget != null;
        var isDir = isLink ? Directory.Exists(real) : Directory.Exists(real);
        var parentV = v.Contains('/') ? v[..v.LastIndexOf('/')] : "";
        var newV = parentV == "" ? newName! : parentV + "/" + newName;
        var newReal = Path.Combine(Path.GetDirectoryName(real)!, newName!);
        if (newV == v) return new Entry(newName!, v, isDir, isLink, info.LinkTarget);
        if (File.Exists(newReal) || Directory.Exists(newReal) || new FileInfo(newReal).LinkTarget != null)
            throw new ServiceException(409, "An entry with that name already exists.");
        try
        {
            if (isLink) { File.CreateSymbolicLink(newReal, info.LinkTarget!); File.Delete(real); } // same folder: relative target still valid
            else if (isDir) Directory.Move(real, newReal);
            else File.Move(real, newReal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ServiceException(409, "Could not rename: " + e.Message); }

        LinkRec Fix(LinkRec r)
        {
            if (r.LibraryPath == v) return r with { FullPath = newReal, LibraryPath = newV, Name = newName! };
            if (!r.LibraryPath.StartsWith(v + "/", StringComparison.Ordinal)) return r;
            return r with
            {
                FullPath = newReal + r.FullPath[real.Length..],
                LibraryPath = newV + r.LibraryPath[v.Length..],
                LibraryParent = r.LibraryParent == v ? newV : newV + r.LibraryParent[v.Length..],
            };
        }
        CacheMutate(c => c.Select(Fix).ToList(), expire: true);
        return new Entry(newName!, newV, isDir, isLink, info.LinkTarget);
    }

    // Resolves an entry in either pane for info/size (the root itself is not an entry).
    private string ResolveAny(string rootName, string v)
    {
        if (rootName == "library") return ResolveLibraryEntry(v);
        if (v == "") throw new ServiceException(400, "Cannot inspect the root.");
        var real = Source.Resolve(v, allowFinalSymlink: true);
        if (new FileInfo(real).LinkTarget == null && !File.Exists(real) && !Directory.Exists(real))
            throw new ServiceException(404, "Entry not found.");
        return real;
    }

    /// <summary>Details for the info dialog. Cheap: folder sizes come from <see cref="GetSize"/>.</summary>
    public InfoResult Info(string rootName, string? path)
    {
        var v = PathResolver.Normalize(path);
        var real = ResolveAny(rootName, v);
        var isDir = Directory.Exists(real);
        FileSystemInfo info = isDir ? new DirectoryInfo(real) : new FileInfo(real);
        var linkTarget = info.LinkTarget;
        var isLink = linkTarget != null;
        var exists = isDir || File.Exists(real);
        long? size = !isDir && exists ? new FileInfo(real).Length : null;
        var targetFull = isLink ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(real)!, linkTarget!)) : null;
        var linkedFrom = rootName == "source" ? GetSourceLinks(v).Select(l => l.LibraryPath).ToList() : null;
        static DateTimeOffset? T(DateTime utc) => utc.Year < 1971 ? null : new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return new InfoResult(info.Name, v, real, isDir, isLink, linkTarget, targetFull, isLink ? exists : null, size,
            T(info.CreationTimeUtc), T(info.LastWriteTimeUtc), T(info.LastAccessTimeUtc), linkedFrom);
    }

    /// <summary>Total size and counts for a folder (symlinks inside are counted separately, never followed or sized); can be slow on big or slow disks.</summary>
    public SizeResult GetSize(string rootName, string? path)
    {
        var v = PathResolver.Normalize(path);
        var real = ResolveAny(rootName, v);
        if (!Directory.Exists(real))
            return new SizeResult(File.Exists(real) ? new FileInfo(real).Length : 0, 0, 0, 0, false);
        long bytes = 0; int files = 0, folders = 0, links = 0; var incomplete = false;
        var stack = new Stack<(string Dir, string V)>();
        stack.Push((real, v));
        while (stack.Count > 0)
        {
            var (dir, vd) = stack.Pop();
            List<FileSystemInfo> items;
            try { items = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { incomplete = true; continue; }
            foreach (var i in items)
            {
                var vi = vd == "" ? i.Name : vd + "/" + i.Name;
                if (rootName == "library" && vi == _excluded) continue; // hidden nested source dir
                if (i.LinkTarget != null) { links++; continue; } // symlinks are counted, not followed or sized
                if (i is DirectoryInfo) { folders++; stack.Push((i.FullName, vi)); }
                else
                {
                    files++;
                    try { bytes += ((FileInfo)i).Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { incomplete = true; }
                }
            }
        }
        return new SizeResult(bytes, files, folders, links, incomplete);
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
        // Fresh scan (not cached): re-pointing must see every link, including ones made outside the app.
        var others = ScanLibrary(fresh: true).Where(l => l.SourceFull != null && l.FullPath != linkPath &&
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
        // The replaced link is gone; re-pointed links now target the library, not the source.
        var repointed = others.Select(o => o.FullPath).ToHashSet();
        CacheMutate(c => c.Where(r => r.FullPath != linkPath)
            .Select(r => repointed.Contains(r.FullPath) ? r with { SourceFull = null, SourceVirtual = null } : r)
            .ToList(), expire: true);
        return new Entry(Path.GetFileName(linkPath), libVirtual, targetIsDir, false, null);
    }
}
