// S4 spike — passkeys, cookies and downloads in an iOS 26 Home Screen web app, served via `tailscale serve`.
// Throwaway. Checks WebAuthn ceremony shape (type, challenge, origin) but NOT signatures — signature
// verification belongs to the real `auth` module (Fido2NetLib). Never logs identity header values.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:47821");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();

var root = app.Environment.ContentRootPath;
var logDir = Path.GetFullPath(Path.Combine(root, "..", "logs"));
Directory.CreateDirectory(logDir);
var logPath = Path.Combine(logDir, $"s4-{DateTime.Now:yyyyMMdd}.log");
var lockObj = new object();
void Log(string m) { lock (lockObj) File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {m}\n"); Console.WriteLine(m); }

var credsPath = Path.Combine(root, "creds.json");
var creds = new ConcurrentDictionary<string, DateTime>(
    File.Exists(credsPath) ? JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(credsPath))! : new());
void SaveCreds() => File.WriteAllText(credsPath, JsonSerializer.Serialize(creds));
var challenges = new ConcurrentDictionary<string, DateTime>();
var sessions = new ConcurrentDictionary<string, DateTime>();

// 5 MB deterministic test file + its hash
var blob = new byte[5 * 1024 * 1024];
new Random(42).NextBytes(blob);
var blobHash = Convert.ToHexString(SHA256.HashData(blob)).ToLowerInvariant();

static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static byte[] FromB64Url(string s)
{
    s = s.Replace('-', '+').Replace('_', '/');
    return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
}

app.Use(async (ctx, next) =>
{
    var ts = ctx.Request.Headers.ContainsKey("Tailscale-User-Login") ? "present" : "absent";
    if (!ctx.Request.Path.StartsWithSegments("/api/log"))
        Log($"REQ {ctx.Request.Method} {ctx.Request.Path} host={ctx.Request.Host} origin={ctx.Request.Headers.Origin} ts-identity={ts} cookie={(ctx.Request.Cookies.ContainsKey("__Host-session") ? "yes" : "no")}");
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-store"
});

string? Validate(JsonElement body, string expectedType, HttpContext ctx)
{
    var cd = JsonDocument.Parse(FromB64Url(body.GetProperty("clientDataJSON").GetString()!)).RootElement;
    var type = cd.GetProperty("type").GetString();
    var challenge = cd.GetProperty("challenge").GetString()!;
    var origin = cd.GetProperty("origin").GetString();
    var expectedOrigin = $"https://{ctx.Request.Host.Host}";
    if (type != expectedType) return $"bad type {type}";
    if (!challenges.TryRemove(challenge, out var issued) || DateTime.UtcNow - issued > TimeSpan.FromMinutes(5)) return "unknown/expired challenge";
    if (origin != expectedOrigin) return $"origin {origin} != {expectedOrigin}";
    return null;
}

app.MapGet("/api/challenge", () =>
{
    var c = B64Url(RandomNumberGenerator.GetBytes(32));
    challenges[c] = DateTime.UtcNow;
    return Results.Json(new { challenge = c });
});

app.MapPost("/api/register", (JsonElement body, HttpContext ctx) =>
{
    var err = Validate(body, "webauthn.create", ctx);
    var id = body.GetProperty("id").GetString()!;
    if (err is not null) { Log($"REGISTER FAIL {err}"); return Results.BadRequest(new { error = err }); }
    creds[id] = DateTime.UtcNow; SaveCreds();
    Log($"REGISTER OK credId={id[..Math.Min(12, id.Length)]}… total={creds.Count}");
    return Results.Json(new { ok = true });
});

app.MapPost("/api/login", (JsonElement body, HttpContext ctx) =>
{
    var err = Validate(body, "webauthn.get", ctx);
    var id = body.GetProperty("id").GetString()!;
    var uv = (FromB64Url(body.GetProperty("authenticatorData").GetString()!)[32] & 0x04) != 0;
    if (err is null && !creds.ContainsKey(id)) err = "unknown credential";
    if (err is not null) { Log($"LOGIN FAIL {err}"); return Results.BadRequest(new { error = err }); }
    var sid = B64Url(RandomNumberGenerator.GetBytes(32));
    sessions[sid] = DateTime.UtcNow;
    ctx.Response.Cookies.Append("__Host-session", sid, new CookieOptions
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromHours(12)
    });
    Log($"LOGIN OK userVerified={uv} credId={id[..Math.Min(12, id.Length)]}…");
    return Results.Json(new { ok = true, userVerified = uv });
});

app.MapGet("/api/me", (HttpContext ctx) =>
{
    var signedIn = ctx.Request.Cookies.TryGetValue("__Host-session", out var sid) && sessions.ContainsKey(sid);
    return Results.Json(new { signedIn, registeredPasskeys = creds.Count });
});

app.MapPost("/api/log", (JsonElement body) => { Log($"CLIENT {body.GetProperty("msg").GetString()}"); return Results.Ok(); });

app.MapGet("/api/download", () =>
    Results.File(blob, "application/octet-stream", "connector-test-5MB.bin", enableRangeProcessing: true));
app.MapGet("/api/download-hash", () => Results.Json(new { sha256 = blobHash, bytes = blob.Length }));

Log($"S4 server up on 127.0.0.1:47821; log={logPath}; test file sha256={blobHash}");
app.Run();
