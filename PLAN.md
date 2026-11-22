# Symlink Manager – Implementation Plan

Requirements: `symlink-manager-requirements.txt` (BR1-6, US1-13). Read it first.

## Decisions (from user)
- Backend: .NET 10 minimal API (C#). Frontend: vanilla HTML/CSS/ES modules + inline SVG, NO build step, NO npm; served as static files from the API's `wwwroot`.
- Config: env vars `SOURCE_DIR`, `LIBRARY_DIR` (also appsettings keys `SymlinkManager:SourceDir` / `LibraryDir`). Run directly with `dotnet run`; Dockerfile at the end.
- No auth now. Keep all endpoints under `/api` so middleware can be added later.
- Symlinks are RELATIVE (e.g. `../../source/dir/file.ext`) so they work across docker mounts.
- Never overwrite existing entries; collisions return 409.
- Env: Alpine container. `export DOTNET_ROOT=/opt/dotnet PATH=$PATH:/opt/dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1`. No node/browser available; frontend JS must be kept testable with pure-function modules checked by simple scripts only if feasible, otherwise reviewed by reading + manual curl of the API.

## Layout
```
/workspace/SymlinkManager/            (src; Program.cs, Services/, Models/, wwwroot/)
/workspace/SymlinkManager.Tests/      (xUnit; temp-dir based)
```

## API contract (paths are "virtual": relative to the root, "" or "/" = root, use "/" separators, never contain `..`)
- `GET /api/config` -> `{ sourceName, libraryName }`
- `GET /api/source/list?path=` and `GET /api/library/list?path=` ->
  `{ root:"source|library", path, parent|null, entries:[Entry] }`
  Entry: `{ name, path, isDirectory, isSymlink, linkTarget? }`
  - source entries add `linkCount` (number of library symlinks resolving to it) 
  - library symlink entries add `target: { path, exists, isDirectory, parentPath } | null` (target resolved to a *source-virtual* path; null if link points outside source or is broken)
  - dirs first, then name-sorted case-insensitive.
- `GET /api/links?sourcePath=<virtual source dir>&libraryPath=<virtual library dir>` -> list of `{ libraryPath, sourcePath }` for symlinks directly in that library dir whose target is directly inside that source dir (for drawing lines).
- `GET /api/source/links?path=` -> all library symlinks pointing at that source entry: `[{ libraryPath, libraryParent, name }]` (used by US8 badge; scan library recursively; cache is optional).
- `POST /api/links` `{ sourcePath, libraryDir, name }` -> 201 with Entry; 409 if name exists; 400 invalid name (no `/`, `..`, empty).
- `POST /api/links/replace` `{ libraryPath }` -> moves the target from source to the link's location (delete link, `Move` target to link path, same name as link). 409 if impossible. After move, other library symlinks pointing at the old target path are re-pointed (relative) to the new location. Errors: 400 not a symlink / target outside source / target missing.
- Path safety: every resolved path must stay inside its root (no traversal, symlinked-dir escape must not allow leaving root for listing). Errors as `{ error }` JSON.

## Phases (each run by a fresh sonnet-5.5 medium subagent, sequentially; architect reviews+tests between)
1. **Backend core**: project scaffold, config, PathResolver (safety), listing endpoints, relative-symlink create, replace operation, static file hosting, and xUnit tests for PathResolver/symlink creation/replace/collisions/traversal.
2. **Backend links queries**: `linkCount`, `target`, `/api/links`, `/api/source/links`, re-pointing after replace; tests.
3. **Frontend**: two panes, listing, navigation (can't leave base), badges (US7-10), SVG connector lines w/ arrow (US6, US12, re-render on scroll/nav/resize), drag-and-drop + name prompt (US11), arrow click -> replace with confirm (US13), error toasts.
4. **Hardening + Docker**: README (config, run, docker w/ volumes), Dockerfile, end-to-end curl smoke script, fix issues.

## Rules for implementers
- Keep it small and plain; no extra frameworks. Do only your phase. Report in <=15 lines: what was built, how to run tests, known gaps.
- Run `dotnet build` and `dotnet test` before finishing; don't leave failing tests.
