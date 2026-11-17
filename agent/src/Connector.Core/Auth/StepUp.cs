using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Auth;

/// <summary>What a step-up approval is bound to: one session, one method, one path, one exact body.</summary>
public sealed record StepUpBinding(string SessionId, string Method, string Path, string BodySha256);

/// <summary>
/// Single-use Face ID approvals for powerful actions (SPEC › auth › Step-up). An approval token is valid for 60 s
/// and only for the exact request it was issued for.
/// </summary>
public sealed class StepUpGrants(TimeProvider time)
{
    public const string Header = "X-Step-Up";
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private sealed record Grant(StepUpBinding Binding, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Grant> _grants = new(StringComparer.Ordinal);

    public string Issue(StepUpBinding binding)
    {
        var token = Base64Url.NewToken();
        _grants[token] = new Grant(binding, time.GetUtcNow() + Lifetime);
        return token;
    }

    /// <summary>Consumes the token (always) and reports whether it matches the request exactly.</summary>
    public bool TryConsume(string? token, StepUpBinding actual)
    {
        if (string.IsNullOrEmpty(token) || !_grants.TryRemove(token, out var grant)) return false;
        return time.GetUtcNow() < grant.Expires && grant.Binding == actual;
    }

    public static string BodyHash(ReadOnlySpan<byte> body) => Convert.ToHexStringLower(SHA256.HashData(body));

    public static string NormalizeMethod(string method) => method.ToUpperInvariant();
}

/// <summary>Endpoint marker: the request body must stay readable for the step-up hash after model binding.</summary>
public sealed class StepUpRequiredMetadata;

public static class StepUpEndpointExtensions
{
    internal const int MaxHashedBody = 1024 * 1024;

    /// <summary>
    /// Buffers step-up requests' bodies before binding reads them, so the filter can hash the exact bytes.
    /// Must run after routing (endpoint known) and before the endpoint.
    /// </summary>
    public static IApplicationBuilder UseStepUpBuffering(this IApplicationBuilder app) => app.Use((http, next) =>
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<StepUpRequiredMetadata>() is not null) http.Request.EnableBuffering(MaxHashedBody);
        return next(http);
    });

    /// <summary>Requires a fresh step-up approval bound to this exact request (method, path+query, body).</summary>
    public static TBuilder RequireStepUp<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new StepUpRequiredMetadata());
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var session = SessionMiddleware.Current(http);
            if (session is null) return Results.Json(new { error = "signin-required" }, statusCode: StatusCodes.Status401Unauthorized);

            if (!http.Request.Body.CanSeek) http.Request.EnableBuffering(MaxHashedBody); // no body binding happened
            http.Request.Body.Position = 0; // binding may already have read it
            using var buffer = new MemoryStream();
            await http.Request.Body.CopyToAsync(buffer, http.RequestAborted);
            http.Request.Body.Position = 0;

            var binding = new StepUpBinding(session.Id, StepUpGrants.NormalizeMethod(http.Request.Method),
                http.Request.Path + http.Request.QueryString, StepUpGrants.BodyHash(buffer.ToArray()));
            var grants = http.RequestServices.GetRequiredService<StepUpGrants>();
            return grants.TryConsume(http.Request.Headers[StepUpGrants.Header], binding)
                ? await next(context)
                : Results.Json(new { error = "step-up-required" }, statusCode: StatusCodes.Status403Forbidden);
        });
        return builder;
    }
}
