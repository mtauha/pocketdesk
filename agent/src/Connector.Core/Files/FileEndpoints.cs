using System.Collections.Concurrent;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;

namespace Connector.Core.Files;

public sealed record FileRoot(string Id, string Name, FolderMode Mode);
public sealed record FileEntry(string Name, string Kind, long? Size, DateTimeOffset Modified);
public sealed record FileListing(FileRoot Root, string Path, IReadOnlyList<FileEntry> Entries, bool Truncated);
public sealed record FileTarget(string Root, string Path);
public sealed record UploadStart(string Root, string Path, string Name, long Size);

/// <summary>Approved uploads: one Face ID covers one file (destination + name + size), single use, 10 minutes.</summary>
public sealed class UploadGrants(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public sealed record Grant(string SessionId, string RootId, string Directory, string Name, long Size, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Grant> _grants = new(StringComparer.Ordinal);

    public string Issue(string sessionId, string rootId, string directory, string name, long size)
    {
        var id = Base64Url.NewToken();
        _grants[id] = new Grant(sessionId, rootId, directory, name, size, time.GetUtcNow() + Lifetime);
        return id;
    }

    public Grant? TryConsume(string id, string? sessionId) =>
        _grants.TryRemove(id, out var grant) && grant.SessionId == sessionId && time.GetUtcNow() < grant.Expires ? grant : null;
}

/// <summary>Browse, download, upload and recycle inside allowed folders (SPEC › files).</summary>
public static class FileEndpoints
{
    public const long MaxUploadBytes = 500L * 1024 * 1024;
    public const int MaxEntries = 2000;

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static RouteGroupBuilder MapFiles(this RouteGroupBuilder api)
    {
        var files = api.MapGroup("/files");

        files.MapGet("/", (string root, string? path, AllowlistStore allowlist) =>
        {
            if (Root(allowlist, root) is not { } folder) return NotFound();
            if (PathGuard.Resolve(folder, path) is not { } full || !Directory.Exists(full)) return NotFound();
            using var handle = PathGuard.OpenDirectory(full);
            if (handle is null || !PathGuard.FinalPathIsInside(handle, folder)) return NotFound();

            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            var entries = new List<FileEntry>();
            var truncated = false;
            foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos("*", options))
            {
                if (entries.Count == MaxEntries) { truncated = true; break; }
                entries.Add(info is DirectoryInfo
                    ? new FileEntry(info.Name, "folder", null, info.LastWriteTimeUtc)
                    : new FileEntry(info.Name, "file", ((FileInfo)info).Length, info.LastWriteTimeUtc));
            }
            entries.Sort((a, b) => a.Kind != b.Kind ? (a.Kind == "folder" ? -1 : 1) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
            return Results.Json(new FileListing(ToRoot(folder), PathGuard.Relative(folder, full), entries, truncated));
        });

        files.MapGet("/content", (string root, string path, HttpContext http, AllowlistStore allowlist, AuditLog audit) =>
        {
            if (Root(allowlist, root) is not { } folder) return NotFound();
            if (PathGuard.Resolve(folder, path) is not { } full || !File.Exists(full)) return NotFound();
            FileStream stream;
            try
            {
                stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "cannot-open" }, statusCode: StatusCodes.Status409Conflict);
            }
            if (!PathGuard.FinalPathIsInside(stream.SafeFileHandle, folder))
            {
                stream.Dispose();
                return NotFound();
            }
            var name = Path.GetFileName(full);
            // Ranged retries would log again; only the first request of a download is recorded.
            if (!http.Request.Headers.ContainsKey("Range"))
            {
                audit.Write("files.download", Describe(folder, full), $"ok; {stream.Length} bytes", SessionMiddleware.Current(http)?.Id);
            }
            return Results.File(stream, ContentTypeOf(name), name, enableRangeProcessing: true);
        });

        files.MapPost("/upload/start", (UploadStart body, HttpContext http, AllowlistStore allowlist, UploadGrants grants) =>
        {
            if (Root(allowlist, body.Root) is not { } folder) return NotFound();
            if (folder.Mode != FolderMode.ReadWrite) return ReadOnly();
            if (!PathGuard.IsSafeName(body.Name)) return Results.Json(new { error = "bad-name" }, statusCode: StatusCodes.Status400BadRequest);
            if (body.Size < 0 || body.Size > MaxUploadBytes) return Results.Json(new { error = "too-big" }, statusCode: StatusCodes.Status400BadRequest);
            if (PathGuard.Resolve(folder, body.Path) is not { } directory || !Directory.Exists(directory) || !PathGuard.DirectoryIsInside(directory, folder)) return NotFound();
            var session = SessionMiddleware.Current(http)!;
            return Results.Json(new { uploadId = grants.Issue(session.Id, folder.Id, directory, body.Name, body.Size) });
        }).RequireStepUp();

        files.MapPut("/upload/{uploadId}", async (string uploadId, HttpContext http, AllowlistStore allowlist, UploadGrants grants, AuditLog audit) =>
        {
            var session = SessionMiddleware.Current(http)?.Id;
            if (grants.TryConsume(uploadId, session) is not { } grant) return Results.Json(new { error = "upload-not-approved" }, statusCode: StatusCodes.Status403Forbidden);
            if (Root(allowlist, grant.RootId) is not { Mode: FolderMode.ReadWrite } folder) return NotFound();
            if (http.Request.ContentLength is { } length && length != grant.Size) return Results.Json(new { error = "size-mismatch" }, statusCode: StatusCodes.Status400BadRequest);
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxUploadBytes;
            if (!Directory.Exists(grant.Directory) || !PathGuard.DirectoryIsInside(grant.Directory, folder)) return NotFound();

            var temp = Path.Combine(grant.Directory, $".connector-upload-{Base64Url.NewToken(9)}.part");
            var written = 0L;
            try
            {
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024, FileOptions.Asynchronous))
                {
                    if (!PathGuard.FinalPathIsInside(output.SafeFileHandle, folder)) throw new UnauthorizedAccessException("outside the allowed folder");
                    File.SetAttributes(temp, FileAttributes.Hidden);
                    var buffer = new byte[256 * 1024];
                    int read;
                    while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
                    {
                        written += read;
                        if (written > grant.Size) throw new InvalidDataException("more data than approved");
                        await output.WriteAsync(buffer.AsMemory(0, read), http.RequestAborted);
                    }
                }
                if (written != grant.Size) throw new InvalidDataException("less data than approved");
                File.SetAttributes(temp, FileAttributes.Normal);
                var final = UniqueName(grant.Directory, grant.Name);
                File.Move(temp, final, overwrite: false);
                audit.Write("files.upload", Describe(folder, final), $"ok; {written} bytes", session);
                return Results.Json(new { ok = true, name = Path.GetFileName(final) });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or BadHttpRequestException)
            {
                TryDeleteOwnTemp(temp);
                audit.Write("files.upload", Describe(folder, Path.Combine(grant.Directory, grant.Name)), "fail: " + ex.GetType().Name, session);
                return Results.Json(new { error = "upload-failed" }, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        // POST with a JSON body (not DELETE with a query) so the Face ID approval binds to the exact target.
        files.MapPost("/delete", (FileTarget body, HttpContext http, AllowlistStore allowlist, IRecycleBin bin, AuditLog audit) =>
        {
            if (Root(allowlist, body.Root) is not { } folder) return NotFound();
            if (folder.Mode != FolderMode.ReadWrite) return ReadOnly();
            if (PathGuard.Resolve(folder, body.Path) is not { } full || PathGuard.Relative(folder, full) == "") return NotFound();
            if (!File.Exists(full) && !Directory.Exists(full)) return NotFound();
            // The item itself may be a link; what matters is that the folder holding it is really inside the root.
            if (!PathGuard.DirectoryIsInside(Path.GetDirectoryName(full)!, folder)) return NotFound();

            var outcome = bin.Recycle(full);
            var session = SessionMiddleware.Current(http)?.Id;
            audit.Write("files.recycle", Describe(folder, full), outcome == RecycleOutcome.Recycled ? "ok" : "fail: " + outcome, session);
            return outcome switch
            {
                RecycleOutcome.Recycled => Results.Json(new { ok = true }),
                RecycleOutcome.NoRecycleBin => Results.Json(new { error = "no-recycle-bin" }, statusCode: StatusCodes.Status409Conflict),
                RecycleOutcome.TooBig => Results.Json(new { error = "too-big-for-recycle-bin" }, statusCode: StatusCodes.Status409Conflict),
                _ => Results.Json(new { error = "recycle-failed" }, statusCode: StatusCodes.Status409Conflict),
            };
        }).RequireStepUp();

        return api;
    }

    private static AllowedFolder? Root(AllowlistStore allowlist, string? id) => allowlist.Folders().FirstOrDefault(f => f.Id == id);

    private static FileRoot ToRoot(AllowedFolder f)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(f.Path));
        return new FileRoot(f.Id, string.IsNullOrEmpty(name) ? f.Path : name, f.Mode);
    }

    private static string Describe(AllowedFolder folder, string full) => $"{ToRoot(folder).Name}/{PathGuard.Relative(folder, full)}";

    private static IResult NotFound() => Results.Json(new { error = "not-found" }, statusCode: StatusCodes.Status404NotFound);

    private static IResult ReadOnly() => Results.Json(new { error = "read-only" }, statusCode: StatusCodes.Status403Forbidden);

    private static string ContentTypeOf(string name) => ContentTypes.TryGetContentType(name, out var type) ? type : "application/octet-stream";

    /// <summary>Never overwrites: "report.pdf" becomes "report (2).pdf" if taken.</summary>
    internal static string UniqueName(string directory, string name)
    {
        var candidate = Path.Combine(directory, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var n = 2; File.Exists(candidate) || Directory.Exists(candidate); n++)
        {
            candidate = Path.Combine(directory, $"{stem} ({n}){extension}");
        }
        return candidate;
    }

    /// <summary>Only ever removes the agent's own half-written temp file.</summary>
    private static void TryDeleteOwnTemp(string temp)
    {
        try
        {
            if (Path.GetFileName(temp).StartsWith(".connector-upload-", StringComparison.Ordinal) && File.Exists(temp))
            {
                File.SetAttributes(temp, FileAttributes.Normal);
                File.Delete(temp);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
