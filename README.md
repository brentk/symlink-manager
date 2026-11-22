# Symlink Manager

Small web app (ASP.NET Core minimal API + vanilla JS frontend, no build step) for managing a
*library* directory of **relative symlinks** that point into a *source* directory. Two panes,
drag-and-drop to create links, link badges/connector lines, and "replace link with the real
file" (moves the target from source into the library and re-points other links).

Features:

- Browse the source and library side by side; link badges and connector lines show which
  library links point at which source items, and folders that contain links get a faded icon.
  Faint, icon-less lines accompany the faded icons: they join a source item to the library
  folder holding its link, and a source folder to the library row holding a link to something
  inside it. Lines to rows scrolled out of view run to the pane edge and fade out.
- A disk-usage meter in the header (used/total, percentage, bar, free) for the filesystem
  holding the library directory.
- The source directory may sit inside the library directory (e.g. source `/data/processing`,
  library `/data`); it is then hidden from the library pane and excluded from link scans.
- Drag a source item onto the library to create a relative symlink; click a connector's arrow
  to replace the link with the real file.
- Library: create folders, and rename or delete files, folders and symlinks (deleting a link
  never touches its target; deleting a folder removes everything inside it).
- Details (ⓘ) on any entry in either pane: full path, type, symlink target or broken state,
  which library links point at a source item, size (folder sizes load in the background) and
  file times.
- The open folders are kept in the URL, so a refresh or bookmark restores the layout.
- Login with a first-run account setup (see [Authentication](#authentication)).

## Configuration

| Variable | Meaning |
|---|---|
| `SOURCE_DIR` | Existing directory holding the real files (also `SymlinkManager:SourceDir`) |
| `LIBRARY_DIR` | Existing directory where links live (also `SymlinkManager:LibraryDir`) |
| `SCAN_CACHE_SECONDS` | Optional (default 60; also `SymlinkManager:ScanCacheSeconds`). Link counts and the faded "contains links" icons need a scan of the whole library, which is slow on big or slow disks (e.g. USB). The scan is cached and refreshed in the background after this many seconds; `0` disables caching. Links changed outside the app can take up to this long to show |
| `DATA_DIR` | Where the login account is stored (`auth.json`); also `SymlinkManager:DataDir`. Defaults to `./config`; the Docker image uses `/config`. Must persist across restarts |
| `ASPNETCORE_URLS` | Listen address, e.g. `http://localhost:5000` |

Both can also be set in `appsettings.json` (`SymlinkManager:SourceDir` /
`SymlinkManager:LibraryDir`, empty by default). Environment variables take
precedence over appsettings. The app exits with an error if either directory
is unset or missing.

## Run

    export SOURCE_DIR=/data/source LIBRARY_DIR=/data/library
    ASPNETCORE_URLS=http://localhost:5000 dotnet run --project SymlinkManager

Optionally set `DATA_DIR` (defaults to `./config`) for the login account; see
[Authentication](#authentication).

### Development (VS Code devcontainer)

`.devcontainer/` mounts `testdata/data` at `/data` (source `/data/processing` inside library
`/data`) and `.vscode/` has launch configs: **Symlink Manager** (plain debug) and
**Attach (hot reload)**, which starts `dotnet watch` (C# edits applied live, `wwwroot` edits
refresh the browser) and attaches the debugger. The login account for development is kept
in `testdata/config`.

Tests: `dotnet test` (from the repo root). End-to-end check: `scripts/smoke.sh`
(builds nothing itself; run `dotnet build` first).

## Docker

    docker build -t symlink-manager .
    docker run --rm -p 8765:8765 \
      -v /data/source:/data/source -v /data/library:/data/library \
      -v "$PWD/config":/config symlink-manager

`/config` holds the login account and must persist. A ready-made `docker-compose.yml.example`
is included (copy it to `docker-compose.yml`, adjust the host path, `docker compose up -d --build`).

**Caveat: links are relative.** A link is stored as e.g. `../../source/dir/file.ext`
(computed inside the container from `/data/library/x/link` to `/data/source/dir/file.ext`).
For the links to also resolve on the host, both mounts must keep the same relative layout
inside and outside the container: mount both under one common parent (here `/data`, with
`source` and `library` as siblings) at the same paths on host and in the container.
Mounting them at unrelated locations produces links that are broken outside the container.

## Security

The app can create, move, rename and delete entries in the mounted directories, so it requires
a login (see [Authentication](#authentication)). Do not expose it publicly, and use HTTPS if it
is reachable from anything but a trusted network. Paths are confined to the two roots (traversal and escaping symlinks are rejected),
and existing entries are never overwritten (collisions return 409).

## Authentication

The app requires a login. On first start there is no account: opening the web UI shows a
"Create your account" form, and creating it requires a one-time **setup code** that is printed
in the server log:

    docker compose logs symlink-manager     # look for "Setup code: XXXX-XXXX"

so only someone with access to the server's logs can claim the app. Restarting the app while no
account exists prints a new code.

- The account (PBKDF2 password hash and a random session-signing key) is stored in
  `DATA_DIR/auth.json`. Mount `DATA_DIR` (`/config` in Docker) as a volume so it persists.
- Sessions are signed cookies (HttpOnly, SameSite=Strict, 14 days); changing the account resets them.
- Five failed attempts from one address lock that address out for a minute.
- **Forgot the password?** Stop the app, delete `auth.json` from the data directory, start it
  again and use the new setup code.
- Run it behind HTTPS (e.g. a reverse proxy). Over plain HTTP the password and session cookie
  can be read by anyone on the network.
