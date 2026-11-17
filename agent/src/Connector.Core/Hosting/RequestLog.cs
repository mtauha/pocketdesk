using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Hosting;

/// <summary>
/// Agent-side timing for every API request, for SPEC success criterion 7 (snapshot p90 &lt; 1.5 s, action p90 &lt; 2 s).
/// One CSV line per request: time, method, route <i>template</i> (no ids, file paths or query strings), status, ms.
/// Rolls over at 5 MB, keeping one previous file. tools/acceptance-report.ps1 reads it.
/// </summary>
public sealed class RequestLog
{
    public const string FileName = "requests.csv";
    private const long MaxBytes = 5 * 1024 * 1024;
    private const string Header = "timestamp,method,route,status,ms";

    private readonly string _path;
    private readonly Lock _gate = new();

    public RequestLog(AgentOptions options) => _path = Path.Combine(options.DataDirectory, FileName);

    public string FilePath => _path;

    public void Write(DateTimeOffset timestamp, string method, string route, int status, double milliseconds)
    {
        var line = string.Join(',',
            timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), method, route,
            status.ToString(CultureInfo.InvariantCulture), milliseconds.ToString("0.0", CultureInfo.InvariantCulture));
        lock (_gate)
        {
            try
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxBytes) File.Move(_path, _path + ".1", overwrite: true);
                var exists = File.Exists(_path);
                using var writer = new StreamWriter(_path, append: true);
                if (!exists) writer.WriteLine(Header);
                writer.WriteLine(line);
            }
            catch (IOException) { } // timing is best effort; never fail a request over it
            catch (UnauthorizedAccessException) { }
        }
    }
}

public sealed class RequestLogMiddleware(RequestDelegate next, RequestLog log, TimeProvider time)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }
        var started = time.GetUtcNow();
        var watch = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
            if (!route.StartsWith('/')) route = "/" + route;
            log.Write(started, context.Request.Method, route, context.Response.StatusCode, watch.Elapsed.TotalMilliseconds);
        }
    }
}
