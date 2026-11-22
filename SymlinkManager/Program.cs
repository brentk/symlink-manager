using SymlinkManager.Models;
using SymlinkManager.Services;

var builder = WebApplication.CreateBuilder(args);

string? Get(string env, string key) =>
    Environment.GetEnvironmentVariable(env) is { Length: > 0 } v ? v : builder.Configuration[key];

string Require(string env, string key)
{
    var v = Get(env, key);
    if (string.IsNullOrWhiteSpace(v))
        throw new InvalidOperationException($"Configuration error: {env} is not set (or appsettings key {key}).");
    if (!Directory.Exists(v))
        throw new InvalidOperationException($"Configuration error: {env} directory does not exist: {v}");
    return v;
}

FileSystemService fs;
var ttlSeconds = double.TryParse(Get("SCAN_CACHE_SECONDS", "SymlinkManager:ScanCacheSeconds"),
    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ttl) && ttl >= 0 ? ttl : 60;
try { fs = new FileSystemService(Require("SOURCE_DIR", "SymlinkManager:SourceDir"), Require("LIBRARY_DIR", "SymlinkManager:LibraryDir"), TimeSpan.FromSeconds(ttlSeconds)); }
catch (InvalidOperationException e) { Console.Error.WriteLine(e.Message); return 1; }
fs.WarmUp(); // start the first library scan now, in the background

builder.Services.AddSingleton(fs);
var app = builder.Build();

app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (ServiceException e)
    {
        ctx.Response.StatusCode = e.Status;
        await ctx.Response.WriteAsJsonAsync(new ErrorResult(e.Message));
    }
    catch (Exception e) when (!ctx.Response.HasStarted)
    {
        var bad = e is BadHttpRequestException or System.Text.Json.JsonException;
        if (!bad) app.Logger.LogError(e, "Unhandled exception");
        ctx.Response.Clear();
        ctx.Response.StatusCode = bad ? 400 : 500;
        await ctx.Response.WriteAsJsonAsync(new ErrorResult(bad ? "Invalid request." : "Internal server error."));
    }
});

// Framework-generated empty error responses (bad JSON, unknown route, ...) become {error} JSON.
app.UseStatusCodePages(async c =>
{
    var r = c.HttpContext.Response;
    r.ContentType = "application/json";
    await r.WriteAsJsonAsync(new ErrorResult(r.StatusCode switch
    {
        400 => "Invalid request.", 404 => "Not found.", 405 => "Method not allowed.", 415 => "Unsupported media type.",
        _ => "Request failed."
    }));
});

// index.html is served with a cache-busting version (newest file time under wwwroot) on its
// CSS/JS URLs, so edits and new builds are picked up without a hard refresh. No build step involved.
string Version() =>
    new DirectoryInfo(app.Environment.WebRootPath).EnumerateFiles("*", SearchOption.AllDirectories)
        .Max(f => f.LastWriteTimeUtc).ToString("yyyyMMddHHmmss");
IResult Index() =>
    Results.Content(
        File.ReadAllText(Path.Combine(app.Environment.WebRootPath, "index.html")).Replace("__V__", Version()),
        "text/html; charset=utf-8");
app.MapGet("/", () => Index());
app.MapGet("/index.html", () => Index());
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");
api.MapGet("/config", (FileSystemService s) => s.GetConfig());
api.MapGet("/source/list", (FileSystemService s, string? path) => s.List("source", path));
api.MapGet("/library/list", (FileSystemService s, string? path) => s.List("library", path));
api.MapGet("/links", (FileSystemService s, string? sourcePath, string? libraryPath) => s.GetLinks(sourcePath, libraryPath));
api.MapGet("/source/links", (FileSystemService s, string? path) => s.GetSourceLinks(path));
api.MapPost("/links",(FileSystemService s, CreateLinkRequest r) =>
{
    var e = s.CreateLink(r.SourcePath, r.LibraryDir, r.Name);
    return Results.Created($"/api/library/list?path={Uri.EscapeDataString(r.LibraryDir ?? "")}", e);
});
api.MapPost("/library/folders", (FileSystemService s, CreateFolderRequest r) =>
{
    var e = s.CreateFolder(r.LibraryDir, r.Name);
    return Results.Created($"/api/library/list?path={Uri.EscapeDataString(e.Path)}", e);
});
api.MapPost("/links/replace", (FileSystemService s, ReplaceRequest r) => s.Replace(r.LibraryPath));
api.MapPost("/library/delete", (FileSystemService s, DeleteRequest r) => { s.Delete(r.Path); return Results.NoContent(); });
api.MapPost("/library/rename", (FileSystemService s, RenameRequest r) => s.Rename(r.Path, r.Name));

app.Run();
return 0;

public partial class Program;
