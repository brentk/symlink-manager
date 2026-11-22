namespace SymlinkManager.Models;

public record TargetInfo(string Path, bool Exists, bool IsDirectory, string? ParentPath);
public record Entry(string Name, string Path, bool IsDirectory, bool IsSymlink, string? LinkTarget)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LinkCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TargetInfo? Target { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ContainsLinks { get; init; }
}
public record LinkPair(string LibraryPath, string SourcePath);
public record SourceLink(string LibraryPath, string LibraryParent, string Name);
public record ListResult(string Root, string Path, string? Parent, List<Entry> Entries);
public record ConfigResult(string SourceName, string LibraryName);
public record CreateLinkRequest(string? SourcePath, string? LibraryDir, string? Name);
public record ReplaceRequest(string? LibraryPath);
public record CreateFolderRequest(string? LibraryDir, string? Name);
public record DeleteRequest(string? Path);
public record RenameRequest(string? Path, string? Name);
public record SetupRequest(string? Username, string? Password, string? Code);
public record LoginRequest(string? Username, string? Password);
public record InfoResult(string Name, string Path, string FullPath, bool IsDirectory, bool IsSymlink, string? LinkTarget,
    string? TargetFullPath, bool? TargetExists, long? Size, DateTimeOffset? Created, DateTimeOffset? Modified,
    DateTimeOffset? Accessed, List<string>? LinkedFrom);
public record SizeResult(long Bytes, int Files, int Folders, int Links, bool Incomplete);
public record DiskResult(long Used, long Total, long Free);
public record ErrorResult(string Error);

public class ServiceException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
