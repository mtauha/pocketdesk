using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Files;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Files;

public class PathGuardTests
{
    private static readonly AllowedFolder Root = new("r1", @"D:\Shared", FolderMode.ReadWrite, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("..")]
    [InlineData("a/../../x")]
    [InlineData(@"a\..\..")]
    [InlineData("report.txt:hidden")]
    [InlineData("file::$DATA")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("lpt9.log")]
    [InlineData(@"\\server\share")]
    [InlineData(@"//server/share")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"C:\Windows")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("a/\u0001b")]
    [InlineData("we*ird")]
    public void Unsafe_paths_are_rejected(string relative) => Assert.Null(PathGuard.Resolve(Root, relative));

    [Theory]
    [InlineData("", @"D:\Shared")]
    [InlineData("Reports", @"D:\Shared\Reports")]
    [InlineData("Reports/2026/q3.pdf", @"D:\Shared\Reports\2026\q3.pdf")]
    [InlineData(@"Reports\notes.txt", @"D:\Shared\Reports\notes.txt")]
    [InlineData("con-notes.txt", @"D:\Shared\con-notes.txt")]
    public void Safe_paths_resolve_under_the_root(string relative, string expected) => Assert.Equal(expected, PathGuard.Resolve(Root, relative));

    [Theory]
    [InlineData(@"D:\Shared", true)]
    [InlineData(@"d:\shared\x", true)]
    [InlineData(@"D:\SharedOther", false)]
    [InlineData(@"D:\Share", false)]
    [InlineData(@"D:\", false)]
    public void Inside_checks_whole_segments_ignoring_case(string path, bool inside) => Assert.Equal(inside, PathGuard.IsInside(path, @"D:\Shared"));
}

public class FileEndpointTests
{
    private sealed class FakeRecycleBin : IRecycleBin
    {
        public List<string> Recycled { get; } = [];
        public RecycleOutcome Next { get; set; } = RecycleOutcome.Recycled;

        public RecycleOutcome Recycle(string path)
        {
            if (Next == RecycleOutcome.Recycled) Recycled.Add(path);
            return Next;
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required TestAgent Agent { get; init; }
        public required TempDir Dir { get; init; }
        public required FakeRecycleBin Bin { get; init; }
        public required AllowedFolder Root { get; init; }
        public required string Session { get; init; }

        public string RootPath => Root.Path;

        public Task<HttpResponseMessage> Get(string path) =>
            Agent.SendAsync(TestAgent.Remote(HttpMethod.Get, path, origin: null, session: Session, intent: true));

        public Task<HttpResponseMessage> WithStepUp(HttpMethod method, string path, string json)
        {
            var id = Agent.Service<SessionStore>().Validate(Session)!.Id;
            var token = Agent.Service<StepUpGrants>().Issue(new StepUpBinding(id, method.Method, path, StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(json))));
            var request = TestAgent.Remote(method, path, session: Session, content: new StringContent(json, Encoding.UTF8, "application/json"));
            request.Headers.Add(StepUpGrants.Header, token);
            return Agent.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            await Agent.DisposeAsync();
            Dir.Dispose();
        }
    }

    private static async Task<Fixture> StartAsync(FolderMode mode = FolderMode.ReadWrite)
    {
        var dir = new TempDir();
        var shared = Directory.CreateDirectory(Path.Combine(dir.Path, "Shared")).FullName;
        Directory.CreateDirectory(Path.Combine(shared, "Reports"));
        File.WriteAllText(Path.Combine(shared, "Reports", "q3.txt"), "quarter three");
        File.WriteAllText(Path.Combine(shared, "notes.md"), "# notes");
        File.WriteAllText(Path.Combine(dir.Path, "outside-secret.txt"), "not yours");
        var bin = new FakeRecycleBin();
        var agent = await TestAgent.StartAsync(configureServices: s => s.AddSingleton<IRecycleBin>(bin));
        var root = agent.Service<AllowlistStore>().AddFolder(shared, mode);
        return new Fixture { Agent = agent, Dir = dir, Bin = bin, Root = root, Session = agent.SignInDirect() };
    }

    private static Task<string> Text(HttpResponseMessage r) => r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Lists_folders_first_then_files()
    {
        await using var f = await StartAsync();

        using var response = await f.Get($"/api/files?root={f.Root.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Text(response);
        Assert.True(body.IndexOf("\"Reports\"", StringComparison.Ordinal) < body.IndexOf("\"notes.md\"", StringComparison.Ordinal));
        Assert.Contains("\"kind\":\"folder\"", body);
        Assert.DoesNotContain("outside-secret", body);
    }

    [Fact]
    public async Task Folder_access_is_sent_as_the_strings_the_phone_compares()
    {
        await using var f = await StartAsync();

        using var roots = await f.Get("/api/folders");
        using var listing = await f.Get($"/api/files?root={f.Root.Id}");

        Assert.Contains("\"mode\":\"read-write\"", await Text(roots));
        Assert.Contains("\"mode\":\"read-write\"", await Text(listing));
    }

    [Fact]
    public async Task Unknown_root_and_escapes_are_404()
    {
        await using var f = await StartAsync();

        using var unknown = await f.Get("/api/files?root=nope");
        using var up = await f.Get($"/api/files?root={f.Root.Id}&path=..");
        using var download = await f.Get($"/api/files/content?root={f.Root.Id}&path=../outside-secret.txt");
        using var stream = await f.Get($"/api/files/content?root={f.Root.Id}&path=notes.md:secret");

        Assert.All([unknown, up, download, stream], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
    }

    [Fact]
    public async Task A_junction_pointing_outside_the_root_is_refused()
    {
        await using var f = await StartAsync();
        var link = Path.Combine(f.RootPath, "escape");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{f.Dir.Path}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
        Assert.True(Directory.Exists(link));

        using var list = await f.Get($"/api/files?root={f.Root.Id}&path=escape");
        using var download = await f.Get($"/api/files/content?root={f.Root.Id}&path=escape/outside-secret.txt");

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
    }

    [Fact]
    public async Task Downloads_stream_with_ranges_and_are_audited_once()
    {
        await using var f = await StartAsync();

        using var full = await f.Get($"/api/files/content?root={f.Root.Id}&path=Reports/q3.txt");
        var ranged = TestAgent.Remote(HttpMethod.Get, $"/api/files/content?root={f.Root.Id}&path=Reports/q3.txt", origin: null, session: f.Session);
        ranged.Headers.Range = new RangeHeaderValue(0, 6);
        using var part = await f.Agent.SendAsync(ranged);

        Assert.Equal("quarter three", await Text(full));
        Assert.Equal("text/plain", full.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("quarter", await Text(part));
        Assert.Single(f.Agent.Service<AuditLog>().Recent(20), e => e.Action == "files.download" && e.Target == "Shared/Reports/q3.txt");
    }

    [Fact]
    public async Task Upload_needs_face_id_then_writes_exactly_the_approved_bytes()
    {
        await using var f = await StartAsync();
        var data = RandomNumberGenerator.GetBytes(300_000);
        var start = $$"""{"root":"{{f.Root.Id}}","path":"Reports","name":"photo.jpg","size":{{data.Length}}}""";

        using var denied = await f.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/files/upload/start", session: f.Session, content: new StringContent(start, Encoding.UTF8, "application/json")));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var approved = await f.WithStepUp(HttpMethod.Post, "/api/files/upload/start", start);
        var uploadId = System.Text.Json.JsonDocument.Parse(await Text(approved)).RootElement.GetProperty("uploadId").GetString();
        using var put = await f.Agent.SendAsync(TestAgent.Remote(HttpMethod.Put, $"/api/files/upload/{uploadId}", session: f.Session, content: new ByteArrayContent(data)));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(f.RootPath, "Reports", "photo.jpg"), TestContext.Current.CancellationToken)));
        Assert.Empty(Directory.GetFiles(Path.Combine(f.RootPath, "Reports"), ".connector-upload-*"));

        // The approval is single use.
        using var again = await f.Agent.SendAsync(TestAgent.Remote(HttpMethod.Put, $"/api/files/upload/{uploadId}", session: f.Session, content: new ByteArrayContent(data)));
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
    }

    [Fact]
    public async Task Upload_never_overwrites_and_rejects_a_size_mismatch()
    {
        await using var f = await StartAsync();

        async Task<HttpResponseMessage> Upload(string name, byte[] data, long approvedSize)
        {
            using var start = await f.WithStepUp(HttpMethod.Post, "/api/files/upload/start", $$"""{"root":"{{f.Root.Id}}","path":"","name":"{{name}}","size":{{approvedSize}}}""");
            var id = System.Text.Json.JsonDocument.Parse(await Text(start)).RootElement.GetProperty("uploadId").GetString();
            return await f.Agent.SendAsync(TestAgent.Remote(HttpMethod.Put, $"/api/files/upload/{id}", session: f.Session, content: new ByteArrayContent(data)));
        }

        using var renamed = await Upload("notes.md", "new"u8.ToArray(), 3);
        using var mismatch = await Upload("other.bin", "12345"u8.ToArray(), 3);

        Assert.Contains("notes (2).md", await Text(renamed));
        Assert.Equal("# notes", await File.ReadAllTextAsync(Path.Combine(f.RootPath, "notes.md"), TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.False(File.Exists(Path.Combine(f.RootPath, "other.bin")));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("a:b")]
    [InlineData("../x")]
    public async Task Upload_rejects_unsafe_names(string name)
    {
        await using var f = await StartAsync();

        using var response = await f.WithStepUp(HttpMethod.Post, "/api/files/upload/start", $$"""{"root":"{{f.Root.Id}}","path":"","name":"{{name}}","size":1}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Read_only_folders_refuse_upload_and_delete()
    {
        await using var f = await StartAsync(FolderMode.Read);

        using var upload = await f.WithStepUp(HttpMethod.Post, "/api/files/upload/start", $$"""{"root":"{{f.Root.Id}}","path":"","name":"x.txt","size":1}""");
        using var delete = await f.WithStepUp(HttpMethod.Post, "/api/files/delete", $$"""{"root":"{{f.Root.Id}}","path":"notes.md"}""");

        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Empty(f.Bin.Recycled);
    }

    [Fact]
    public async Task Delete_needs_face_id_and_goes_to_the_recycle_bin()
    {
        await using var f = await StartAsync();
        var body = $$"""{"root":"{{f.Root.Id}}","path":"notes.md"}""";

        using var denied = await f.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/files/delete", session: f.Session, content: new StringContent(body, Encoding.UTF8, "application/json")));
        using var ok = await f.WithStepUp(HttpMethod.Post, "/api/files/delete", body);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal([Path.Combine(f.RootPath, "notes.md")], f.Bin.Recycled);
        Assert.Contains(f.Agent.Service<AuditLog>().Recent(10), e => e.Action == "files.recycle" && e.Result == "ok");
    }

    [Fact]
    public async Task Delete_fails_rather_than_deleting_permanently()
    {
        await using var f = await StartAsync();
        f.Bin.Next = RecycleOutcome.TooBig;

        using var response = await f.WithStepUp(HttpMethod.Post, "/api/files/delete", $$"""{"root":"{{f.Root.Id}}","path":"notes.md"}""");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("too-big-for-recycle-bin", await Text(response));
        Assert.True(File.Exists(Path.Combine(f.RootPath, "notes.md")));
    }

    [Fact]
    public async Task The_root_itself_cannot_be_deleted()
    {
        await using var f = await StartAsync();

        using var response = await f.WithStepUp(HttpMethod.Post, "/api/files/delete", $$"""{"root":"{{f.Root.Id}}","path":""}""");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(f.Bin.Recycled);
    }
}
