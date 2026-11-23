using System.Net;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Microsoft.AspNetCore.Routing;
using Connector.Core.Files;
using Connector.Core.Input;
using Connector.Core.Locking;
using Connector.Core.Machine;
using Connector.Core.Phone;
using Connector.Core.Windows;
using Connector.Core.Security;
using Microsoft.AspNetCore.HttpOverrides;
using Connector.Core.Power;
using Connector.Core.Status;
using Connector.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Connector.Core.Hosting;

/// <summary>Builds the agent's HTTP host. Kestrel listens on loopback only; `tailscale serve` fronts it (SPEC › Network & trust layout).</summary>
public static class AgentHost
{
    public static WebApplication Build(
        AgentOptions options,
        Action<WebApplicationBuilder>? configureBuilder = null,
        Func<bool>? lockProbe = null,
        Action<RouteGroupBuilder>? configureApi = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = options.WebRootPath,
        });

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        var database = new Database(options.DatabasePath);
        database.Migrate();

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(database);
        builder.Services.AddSingleton<AuditLog>();
        builder.Services.AddSingleton<RequestLog>();
        builder.Services.AddSingleton<SettingsStore>();
        builder.Services.AddSingleton<TrustSettings>();
        builder.Services.AddSingleton<PasskeyStore>();
        builder.Services.AddSingleton<SessionStore>();
        builder.Services.AddSingleton<ChallengeCache>();
        builder.Services.AddSingleton<PairingService>();
        builder.Services.AddSingleton<StepUpGrants>();
        builder.Services.AddSingleton<SessionExpirySweeper>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<SessionExpirySweeper>());
        builder.Services.AddSingleton<AllowlistStore>();
        builder.Services.AddSingleton<AppIdentityResolver>();
        builder.Services.AddSingleton<RunningApps>();
        builder.Services.AddSingleton<AppElevations>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(IWindowAutomation)))
        {
            builder.Services.AddSingleton<IWindowAutomation, UiaWindowAutomation>();
        }
        builder.Services.AddSingleton(new LockMonitor(lockProbe ?? InputDesktop.IsLocked));
        builder.Services.AddSingleton<RemoteAccessState>();
        builder.Services.AddSingleton<DisplayKeepAwake>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(IPowerRequest)))
        {
            builder.Services.AddSingleton<IPowerRequest>(sp => sp.GetRequiredService<DisplayKeepAwake>());
        }
        builder.Services.AddSingleton<KeepAwake>();
        builder.Services.AddSingleton<UploadGrants>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(IRecycleBin)))
        {
            builder.Services.AddSingleton<IRecycleBin, ShellRecycleBin>();
        }
        if (!builder.Services.Any(s => s.ServiceType == typeof(ISystemActions)))
        {
            builder.Services.AddSingleton<ISystemActions, Win32SystemActions>();
        }

        builder.Services.AddSingleton<Connector.Core.Phone.PhoneSync>();
        builder.Services.AddSingleton<Connector.Core.Schedules.ScheduleStore>();
        builder.Services.AddSingleton<Connector.Core.Schedules.ScheduleChains>();
        builder.Services.AddSingleton<Connector.Core.Schedules.WorkflowStore>();
        builder.Services.AddSingleton<Connector.Core.Schedules.LaptopActions>();
        builder.Services.AddSingleton<Connector.Core.Schedules.WorkflowEngine>();
        builder.Services.AddSingleton<Connector.Core.Schedules.WorkflowExport>();
        builder.Services.AddSingleton<Connector.Core.Push.PushStore>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(Connector.Core.Push.IPushTransport)))
        {
            builder.Services.AddSingleton<Connector.Core.Push.IPushTransport, Connector.Core.Push.HttpPushTransport>();
        }
        builder.Services.AddSingleton<Connector.Core.Push.PushSender>();
        builder.Services.AddSingleton<Connector.Core.Schedules.ScheduleReminders>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(Connector.Core.Power.IWakeHardware)))
        {
            builder.Services.AddSingleton<Connector.Core.Power.IWakeHardware, Connector.Core.Power.Win32WakeHardware>();
        }
        builder.Services.AddSingleton<Connector.Core.Schedules.ScheduleWake>();
        builder.Services.AddSingleton<Connector.Core.Schedules.ScheduleRunner>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Connector.Core.Schedules.ScheduleRunner>());
        builder.Services.AddSingleton<InputSessions>();
        builder.Services.AddSingleton<InputConnection>();
        if (!builder.Services.Any(s => s.ServiceType == typeof(IInputInjector)))
        {
            builder.Services.AddSingleton<IInputInjector, Win32InputInjector>();
        }

        configureBuilder?.Invoke(builder);

        var app = builder.Build();

        app.UseMiddleware<RequestLogMiddleware>();
        // Only loopback (tailscale serve) is a trusted proxy — the default KnownProxies.
        app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });
        app.UseWebSockets();
        app.UseMiddleware<RemoteGuardMiddleware>();
        app.UseMiddleware<SessionMiddleware>();
        app.UseRouting();
        app.UseStepUpBuffering();

        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = SetCacheHeaders });

        var api = app.MapGroup("/api");
        api.MapStatus();
        api.MapAuth();
        api.MapPhone();
        api.MapPhoneSync();
        api.MapWindows();
        api.MapSystem();
        api.MapFiles();
        api.MapInput();
        Connector.Core.Schedules.ScheduleEndpoints.MapSchedules(api);
        Connector.Core.Schedules.WorkflowEndpoints.MapWorkflows(api);
        Connector.Core.Push.PushEndpoints.MapPush(api);
        configureApi?.Invoke(api);

        // Unknown API paths are real 404s, never the app shell.
        app.MapFallback("/api/{**rest}", () => Results.NotFound());
        // Client-side routes (e.g. /apps/workfolio) load the app shell.
        app.MapFallbackToFile("{**path:nonfile}", "index.html", new StaticFileOptions { OnPrepareResponse = SetCacheHeaders });
        return app;
    }

    /// <summary>Hashed assets are immutable; the shell, manifest and service worker must always revalidate.</summary>
    private static void SetCacheHeaders(StaticFileResponseContext context)
    {
        context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    }
}
