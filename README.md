# Symlink Manager

Small web app (ASP.NET Core minimal API + vanilla JS frontend, no build step) for managing a
*library* directory of **relative symlinks** that point into a *source* directory. Two panes,
drag-and-drop to create links, link badges/connector lines, and "replace link with the real
file" (moves the target from source into the library and re-points other links).

## Configuration

| Variable | Meaning |
|---|---|
| `SOURCE_DIR` | Existing directory holding the real files (also `SymlinkManager:SourceDir`) |
| `LIBRARY_DIR` | Existing directory where links live (also `SymlinkManager:LibraryDir`) |
| `SCAN_CACHE_SECONDS` | Optional (default 60; also `SymlinkManager:ScanCacheSeconds`). Link counts and the faded "contains links" icons need a scan of the whole library, which is slow on big or slow disks (e.g. USB). The scan is cached and refreshed in the background after this many seconds; `0` disables caching. Links changed outside the app can take up to this long to show |
| `ASPNETCORE_URLS` | Listen address, e.g. `http://localhost:5000` |

Both can also be set in `appsettings.json` (`SymlinkManager:SourceDir` /
`SymlinkManager:LibraryDir`, empty by default). Environment variables take
precedence over appsettings. The app exits with an error if either directory
is unset or missing.

## Run

    export SOURCE_DIR=/data/source LIBRARY_DIR=/data/library
    ASPNETCORE_URLS=http://localhost:5000 dotnet run --project SymlinkManager

Tests: `dotnet test` (from the repo root). End-to-end check: `scripts/smoke.sh`
(builds nothing itself; run `dotnet build` first).

## Docker

    docker build -t symlink-manager .
    docker run --rm -p 8765:8765 \
      -v /data/source:/data/source -v /data/library:/data/library symlink-manager

**Caveat: links are relative.** A link is stored as e.g. `../../source/dir/file.ext`
(computed inside the container from `/data/library/x/link` to `/data/source/dir/file.ext`).
For the links to also resolve on the host, both mounts must keep the same relative layout
inside and outside the container: mount both under one common parent (here `/data`, with
`source` and `library` as siblings) at the same paths on host and in the container.
Mounting them at unrelated locations produces links that are broken outside the container.

## Security

There is **no authentication**. The app can create, move, and delete entries in the mounted
directories. Do not expose it publicly; bind to localhost or put it behind an authenticating
reverse proxy. Paths are confined to the two roots (traversal and escaping symlinks are rejected),
and existing entries are never overwritten (collisions return 409).
